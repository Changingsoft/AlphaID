using AlphaIdPlatform.Oidc;

namespace AlphaIdPlatform.Tests;

/// <summary>
/// <see cref="PairwiseSubjectIdGenerator"/> 与 <see cref="PairwiseSubjectService"/> 的单元测试。
/// </summary>
public class PairwiseSubjectTests
{
    private const string Salt = "0123456789abcdef-salt";
    private const string ClientId = "client-a";
    private const string SubjectId = "d2480421-8a15-4292-8e8f-06985a1f645b";

    [Fact]
    public void GeneratorIsDeterministicAndStable()
    {
        string value = PairwiseSubjectIdGenerator.Compute(Salt, ClientId, SubjectId);
        Assert.Equal(value, PairwiseSubjectIdGenerator.Compute(Salt, ClientId, SubjectId));
        Assert.Equal(43, value.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", value);
        Assert.DoesNotContain(SubjectId, value);
    }

    [Fact]
    public void GeneratorSeparatesClientsAndSalts()
    {
        string baseline = PairwiseSubjectIdGenerator.Compute(Salt, ClientId, SubjectId);
        Assert.NotEqual(baseline, PairwiseSubjectIdGenerator.Compute(Salt, "client-b", SubjectId));
        Assert.NotEqual(baseline, PairwiseSubjectIdGenerator.Compute("another-salt-0123456789", ClientId, SubjectId));
        Assert.NotEqual(baseline, PairwiseSubjectIdGenerator.Compute(Salt, ClientId, "another-subject"));
        // 即使两个客户端误用同一把盐，client_id 进入哈希消息也能防止跨客户端关联。
        Assert.NotEqual(
            PairwiseSubjectIdGenerator.Compute(Salt, "client-a", SubjectId),
            PairwiseSubjectIdGenerator.Compute(Salt, "client-b", SubjectId));
    }

    [Fact]
    public void GeneratedSaltIsRandomBase64Url()
    {
        string salt = PairwiseSubjectIdGenerator.GenerateSalt();
        Assert.Equal(43, salt.Length);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", salt);
        Assert.True(salt.Length >= PairwiseSubjectIdGenerator.MinSaltLength);
        Assert.NotEqual(salt, PairwiseSubjectIdGenerator.GenerateSalt());
    }

    [Fact]
    public void GeneratorRejectsEmptyArguments()
    {
        Assert.ThrowsAny<ArgumentException>(() => PairwiseSubjectIdGenerator.Compute("", ClientId, SubjectId));
        Assert.ThrowsAny<ArgumentException>(() => PairwiseSubjectIdGenerator.Compute(Salt, "", SubjectId));
        Assert.ThrowsAny<ArgumentException>(() => PairwiseSubjectIdGenerator.Compute(Salt, ClientId, ""));
    }

    [Fact]
    public async Task EmptySaltReturnsLocalSubjectWithoutTouchingStore()
    {
        FakeStore store = new();
        PairwiseSubjectService service = new(store);

        Assert.Equal(SubjectId, await service.GetSubjectIdAsync(ClientId, null, SubjectId));
        Assert.Equal(SubjectId, await service.GetSubjectIdAsync(ClientId, "", SubjectId));
        Assert.Equal(SubjectId, await service.GetSubjectIdAsync(ClientId, "   ", SubjectId));
        Assert.Equal(0, store.FindCalls);
        Assert.Empty(store.PairwiseSubjects);
    }

    [Fact]
    public async Task LifecycleFollowsPersistedFirstSemantics()
    {
        FakeStore store = new();
        PairwiseSubjectService service = new(store);
        string expected = PairwiseSubjectIdGenerator.Compute(Salt, ClientId, SubjectId);

        // 首次：计算并持久化。
        Assert.Equal(expected, await service.GetSubjectIdAsync(ClientId, Salt, SubjectId));
        Assert.Single(store.PairwiseSubjects);
        Assert.Equal(SubjectId, await service.ResolveLocalSubjectIdAsync(ClientId, expected));

        // 换盐：已有活跃值不变，不重算。
        string newSalt = "fedcba9876543210-salt";
        Assert.Equal(expected, await service.GetSubjectIdAsync(ClientId, newSalt, SubjectId));
        Assert.Equal(expected, store.PairwiseSubjects.Single().PairwiseSubjectId);

        // 清盐：直接返回本地主体标识，持久化行保留。
        Assert.Equal(SubjectId, await service.GetSubjectIdAsync(ClientId, null, SubjectId));
        Assert.Null(store.PairwiseSubjects.Single().ResetAt);

        // 重新加盐：未重置的旧值继续有效。
        Assert.Equal(expected, await service.GetSubjectIdAsync(ClientId, newSalt, SubjectId));

        // 重置：软失效旧行，按当前盐生成新值。
        Assert.Equal(1, await service.ResetClientAsync(ClientId));
        Assert.NotNull(store.PairwiseSubjects.First().ResetAt);
        string newExpected = PairwiseSubjectIdGenerator.Compute(newSalt, ClientId, SubjectId);
        Assert.Equal(newExpected, await service.GetSubjectIdAsync(ClientId, newSalt, SubjectId));
        Assert.NotEqual(expected, newExpected);

        Assert.Equal(2, store.PairwiseSubjects.Count());
        Assert.Null(await service.ResolveLocalSubjectIdAsync(ClientId, expected));
        Assert.Equal(SubjectId, await service.ResolveLocalSubjectIdAsync(ClientId, newExpected));
    }

    [Fact]
    public async Task ConcurrentFirstIssuanceReturnsExistingRowAfterConflict()
    {
        FakeStore store = new();
        const string raced = "raced-pairwise-value";
        store.BeforeTryCreate = entry =>
        {
            store.InsertRacingRow(new PairwiseSubject
            {
                ClientId = entry.ClientId,
                SubjectId = entry.SubjectId,
                PairwiseSubjectId = raced,
                Algorithm = PairwiseSubjectIdGenerator.AlgorithmV1,
                CreatedAt = DateTimeOffset.UtcNow,
                LastIssuedAt = DateTimeOffset.UtcNow,
            });
            return false;
        };

        PairwiseSubjectService service = new(store);
        Assert.Equal(raced, await service.GetSubjectIdAsync(ClientId, Salt, SubjectId));
        Assert.Single(store.PairwiseSubjects);
    }

    private sealed class FakeStore : IPairwiseSubjectStore
    {
        private readonly List<PairwiseSubject> _items = [];
        private int _nextId = 1;

        public Func<PairwiseSubject, bool>? BeforeTryCreate { get; set; }

        public int FindCalls { get; private set; }

        public IQueryable<PairwiseSubject> PairwiseSubjects => _items.Select(Clone).AsQueryable();

        public void InsertRacingRow(PairwiseSubject entry)
        {
            entry.Id = 1000;
            _items.Add(Clone(entry));
        }

        public Task<PairwiseSubject?> FindActiveAsync(string clientId, string subjectId, CancellationToken cancellationToken = default)
        {
            FindCalls++;
            PairwiseSubject? found = _items.FirstOrDefault(p =>
                p.ClientId == clientId && p.SubjectId == subjectId && p.ResetAt == null);
            return Task.FromResult(found == null ? null : Clone(found));
        }

        public Task<PairwiseSubject?> FindActiveByPairwiseSubjectIdAsync(string clientId, string pairwiseSubjectId, CancellationToken cancellationToken = default)
        {
            FindCalls++;
            PairwiseSubject? found = _items.FirstOrDefault(p =>
                p.ClientId == clientId && p.PairwiseSubjectId == pairwiseSubjectId && p.ResetAt == null);
            return Task.FromResult(found == null ? null : Clone(found));
        }

        public Task<bool> TryCreateAsync(PairwiseSubject entry, CancellationToken cancellationToken = default)
        {
            if (BeforeTryCreate != null && !BeforeTryCreate(entry))
                return Task.FromResult(false);

            bool duplicate = _items.Any(p => p.ResetAt == null
                                             && p.ClientId == entry.ClientId
                                             && (p.SubjectId == entry.SubjectId || p.PairwiseSubjectId == entry.PairwiseSubjectId));
            if (duplicate)
                return Task.FromResult(false);

            entry.Id = _nextId++;
            _items.Add(Clone(entry));
            return Task.FromResult(true);
        }

        public Task TouchAsync(int id, DateTimeOffset when, CancellationToken cancellationToken = default)
        {
            PairwiseSubject? entry = _items.FirstOrDefault(p => p.Id == id && p.ResetAt == null);
            if (entry != null)
                entry.LastIssuedAt = when;
            return Task.CompletedTask;
        }

        public Task<int> ResetClientAsync(string clientId, DateTimeOffset when, CancellationToken cancellationToken = default)
        {
            List<PairwiseSubject> active = _items
                .Where(p => p.ClientId == clientId && p.ResetAt == null)
                .ToList();
            foreach (PairwiseSubject entry in active)
                entry.ResetAt = when;
            return Task.FromResult(active.Count);
        }

        private static PairwiseSubject Clone(PairwiseSubject source)
        {
            return new PairwiseSubject
            {
                Id = source.Id,
                ClientId = source.ClientId,
                SubjectId = source.SubjectId,
                PairwiseSubjectId = source.PairwiseSubjectId,
                Algorithm = source.Algorithm,
                CreatedAt = source.CreatedAt,
                LastIssuedAt = source.LastIssuedAt,
                ResetAt = source.ResetAt,
            };
        }
    }
}
