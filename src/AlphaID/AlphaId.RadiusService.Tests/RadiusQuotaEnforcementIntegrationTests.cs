using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;
using AlphaId.Radius.Quota;
using AlphaId.RadiusService.Accounting;
using AlphaId.RadiusService.Quota;
using AlphaId.RadiusService.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 真实 UDP 联调：验证认证时配额判定的接入效果——
/// 超限被拒绝时回 Access-Reject + Reply-Message、不下发 Class、认证日志记为失败；
/// 放行时 Access-Accept 携带策略属性（如 Session-Timeout），认证会话记录带归属主体。
/// </summary>
public sealed class RadiusQuotaEnforcementIntegrationTests
{
    private const string SharedSecret = "testing123";

    private sealed class TestCertificateProvider : ICertificateProvider
    {
        public Task<X509Certificate2> GetServerCertificateAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<X509Certificate2>(null!);
    }

    private sealed class StubPasswordAuthenticator : IPasswordAuthenticator
    {
        public Task<PasswordVerificationResult> VerifyAsync(string userName, string password, CancellationToken cancellationToken = default)
            => Task.FromResult(PasswordVerificationResult.Succeeded);

        public Task<string?> GetNtHashAsync(string userName, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(null);
    }

    private sealed class StubPapAuthenticator : IRadiusAuthenticator
    {
        public bool CanHandle(RadiusAuthenticationContext context)
            => context.UserName != null && context.Password != null;

        public Task<RadiusAuthenticationResult> AuthenticateAsync(RadiusAuthenticationContext context, CancellationToken cancellationToken = default)
            => Task.FromResult(RadiusAuthenticationResult.Success());
    }

    private static async Task<(RadiusPacket Response, InMemoryRadiusAuthLogStore LogStore)> SendPapRequestAsync(
        RadiusClient client,
        IRadiusQuotaEvaluator quotaEvaluator,
        IRadiusSubjectResolver subjectResolver,
        IRadiusAuthSessionStore? authSessionStore = null)
    {
        var logStore = new InMemoryRadiusAuthLogStore();
        var sessionStore = authSessionStore ?? new InMemoryRadiusAuthSessionStore();
        var (scopeFactory, _) = RadiusTestServiceFactory.Build(
            client, new StubPasswordAuthenticator(), new TestCertificateProvider(),
            [new StubPapAuthenticator()],
            authLogStore: logStore,
            authSessionStore: sessionStore,
            subjectResolver: subjectResolver,
            quotaEvaluator: quotaEvaluator);

        var server = new RadiusUdpServer(
            scopeFactory,
            new RadiusResponseCache(),
            Options.Create(new RadiusServerOptions()),
            NullLogger<RadiusUdpServer>.Instance)
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        };

        await server.StartAsync(CancellationToken.None);
        try
        {
            IPEndPoint serverEndPoint = server.ActualEndPoint!;

            byte[] requestAuthenticator = RadiusAuthenticator.CreateRequest();
            byte[] encryptedPassword = RadiusAuthenticator.EncryptPassword("password123", SharedSecret, requestAuthenticator);
            var attributes = new List<RadiusAttribute>
            {
                new(RadiusAttributeType.UserName, "alice"),
                new(RadiusAttributeType.UserPassword, encryptedPassword),
            };
            var request = new RadiusPacket(RadiusCode.AccessRequest, 1, requestAuthenticator, attributes);

            using var udp = new UdpClient(AddressFamily.InterNetwork);
            await udp.SendAsync(request.Encode(), serverEndPoint, TestContext.Current.CancellationToken);
            UdpReceiveResult response = await udp.ReceiveAsync(TestContext.Current.CancellationToken);
            return (RadiusPacketParser.Parse(response.Buffer), logStore);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task PapRequest_QuotaExceeded_ReturnsAccessRejectWithReplyMessage_AndNoClass()
    {
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        IRadiusSubjectResolver subjectResolver = new InMemoryRadiusSubjectResolver((_, _, _) => "person-1");
        IRadiusQuotaEvaluator quotaEvaluator = new InMemoryRadiusQuotaEvaluator((_, subjectId) =>
            subjectId == "person-1"
                ? RadiusQuotaOutcome.Reject(EfRadiusQuotaEvaluator.QuotaExceededMessage)
                : RadiusQuotaOutcome.Allow());

        var sessionStore = new InMemoryRadiusAuthSessionStore();
        (RadiusPacket response, InMemoryRadiusAuthLogStore logStore) =
            await SendPapRequestAsync(client, quotaEvaluator, subjectResolver, sessionStore);

        Assert.Equal(RadiusCode.AccessReject, response.Code);
        Assert.Null(response.GetAttribute(RadiusAttributeType.Class));
        Assert.Equal(EfRadiusQuotaEvaluator.QuotaExceededMessage, response.GetString(RadiusAttributeType.ReplyMessage));

        Assert.Empty(sessionStore.Sessions);

        AuthLogRecord log = Assert.Single(logStore.Records);
        Assert.False(log.Succeeded);
        Assert.Equal(EfRadiusQuotaEvaluator.QuotaExceededMessage, log.FailureReason);
    }

    [Fact]
    public async Task PapRequest_QuotaAllowed_ReturnsAccessAcceptWithPolicyAttributes_AndSubjectRecorded()
    {
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        IRadiusSubjectResolver subjectResolver = new InMemoryRadiusSubjectResolver((_, _, _) => "person-1");
        IRadiusQuotaEvaluator quotaEvaluator = new InMemoryRadiusQuotaEvaluator((_, _) =>
            RadiusQuotaOutcome.Allow([RadiusQuotaAttributeBuilder.BuildSessionTimeout(120)]));

        var sessionStore = new InMemoryRadiusAuthSessionStore();
        (RadiusPacket response, InMemoryRadiusAuthLogStore logStore) =
            await SendPapRequestAsync(client, quotaEvaluator, subjectResolver, sessionStore);

        Assert.Equal(RadiusCode.AccessAccept, response.Code);
        RadiusAttribute? classAttr = response.GetAttribute(RadiusAttributeType.Class);
        Assert.NotNull(classAttr);

        RadiusAttribute sessionTimeout = Assert.IsType<RadiusAttribute>(response.GetAttribute(RadiusAttributeType.SessionTimeout));
        Assert.Equal(new byte[] { 0, 0, 0, 120 }, sessionTimeout.Value);

        RadiusAuthSession recorded = Assert.Single(sessionStore.Sessions);
        Assert.Equal(classAttr!.GetString(), recorded.AuthClass);
        Assert.Equal("person-1", recorded.SubjectId);
        Assert.Equal("alice", recorded.UserName);

        AuthLogRecord log = Assert.Single(logStore.Records);
        Assert.True(log.Succeeded);
    }

    private sealed class RejectingAuthSessionStore(string reason) : IRadiusAuthSessionStore
    {
        public Task<RadiusAuthAdmission> AdmitAsync(
            RadiusClient client,
            RadiusAuthenticationMethod authMethod,
            string? userName,
            string? callingStationId,
            string? subjectId,
            CancellationToken cancellationToken = default)
            => Task.FromResult(RadiusAuthAdmission.Rejected(reason));
    }

    [Fact]
    public async Task PapRequest_AdmissionRejected_ReturnsAccessRejectWithReplyMessage_AndNoClass()
    {
        // 凭证与配额都通过，但并发终端准入拒绝：应返回 Access-Reject + 拒绝消息、不下发 Class、认证日志记失败。
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        IRadiusSubjectResolver subjectResolver = new InMemoryRadiusSubjectResolver((_, _, _) => "person-1");
        IRadiusQuotaEvaluator quotaEvaluator = new InMemoryRadiusQuotaEvaluator((_, _) => RadiusQuotaOutcome.Allow());
        const string rejectReason = "并发终端数已达上限（1）。";

        (RadiusPacket response, InMemoryRadiusAuthLogStore logStore) =
            await SendPapRequestAsync(client, quotaEvaluator, subjectResolver, new RejectingAuthSessionStore(rejectReason));

        Assert.Equal(RadiusCode.AccessReject, response.Code);
        Assert.Null(response.GetAttribute(RadiusAttributeType.Class));
        Assert.Equal(rejectReason, response.GetString(RadiusAttributeType.ReplyMessage));

        AuthLogRecord log = Assert.Single(logStore.Records);
        Assert.False(log.Succeeded);
        Assert.Equal(rejectReason, log.FailureReason);
    }
}
