using IntegrationTestUtilities;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdSubjects.Tests;

[Collection(nameof(ServiceProviderCollection))]
public class ApplicationUserManagerTest(ServiceProviderFixture serviceProvider)
{
    [Fact]
    public async Task SetTimeZone()
    {
        using IServiceScope scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<ApplicationUser>>();
        var user = new ApplicationUser("TestUser");
        await manager.CreateAsync(user);

        //using IANA time zone name
        IdentityResult result = await manager.SetTimeZone(user, "Asia/Shanghai");
        Assert.True(result.Succeeded);
        Assert.Equal("Asia/Shanghai", user.TimeZone);

        //using Microsoft time zone name
        result = await manager.SetTimeZone(user, "China Standard Time");
        Assert.True(result.Succeeded);
        Assert.Equal("Asia/Shanghai", user.TimeZone);
    }

    [Fact]
    public async Task SetLocale()
    {
        using IServiceScope scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<ApplicationUser>>();
        var user = new ApplicationUser("TestUser");
        await manager.CreateAsync(user);

        //using a valid locale name
        IdentityResult result = await manager.SetLocale(user, "zh-CN");
        Assert.True(result.Succeeded);
        Assert.Equal("zh-CN", user.Locale);

        //using another valid locale name
        result = await manager.SetLocale(user, "en-US");
        Assert.True(result.Succeeded);
        Assert.Equal("en-US", user.Locale);

        //using null clears the locale (use default language)
        result = await manager.SetLocale(user, null);
        Assert.True(result.Succeeded);
        Assert.Null(user.Locale);
    }

    [Fact]
    public async Task SetLocaleWithInvalidName()
    {
        using IServiceScope scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<ApplicationUser>>();
        var user = new ApplicationUser("TestUser");
        await manager.CreateAsync(user);

        IdentityResult result = await manager.SetLocale(user, "not-a-real-locale");
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task CreateWithPassword()
    {
        using IServiceScope scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<ApplicationUser>>();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        manager.TimeProvider = new FrozenTimeProvider(now);
        var user = new ApplicationUser("TestUser");
        IdentityResult result = await manager.CreateAsync(user, "Pass123$");

        Assert.True(result.Succeeded);
        Assert.NotNull(user.PasswordHash);
        Assert.Equal(now, user.PasswordLastSet!.Value);
        Assert.Equal(now, user.WhenCreated);
        Assert.Equal(now, user.WhenChanged);

        //创建带密码的用户时，应同步派生 NT 哈希用于 RADIUS 认证。
        Assert.Equal(NtHash.Compute("Pass123$"), user.NtHash);
    }

    [Fact]
    public async Task CreateWithoutPassword()
    {
        using IServiceScope scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<ApplicationUser>>();

        manager.TimeProvider = new FrozenTimeProvider();

        var user = new ApplicationUser("TestUser");

        IdentityResult result = await manager.CreateAsync(user);

        Assert.True(result.Succeeded);
        Assert.False(user.PasswordLastSet.HasValue);
        Assert.Equal(manager.TimeProvider.GetUtcNow(), user.WhenCreated);
        Assert.Equal(manager.TimeProvider.GetUtcNow(), user.WhenChanged);

        //无密码用户不应有 NT 哈希（无法使用 RADIUS 认证）。
        Assert.Null(user.NtHash);
    }

    [Fact]
    public async Task CreateWithPasswordAndMustChange()
    {
        using IServiceScope scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<ApplicationUser>>();

        manager.TimeProvider = new FrozenTimeProvider();

        var user = new ApplicationUser("TestUser");
        IdentityResult result = await manager.CreateAsync(user, "Pass123$", mustChangePassword: true);

        Assert.True(result.Succeeded);
        Assert.NotNull(user.PasswordHash);
        Assert.Null(user.PasswordLastSet);

        //强制首登改密的用户，在改密前不应获得无线认证凭据。
        Assert.Null(user.NtHash);
    }

    [Fact]
    public async Task ResetPasswordForNoPasswordUser()
    {
        using var scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<ApplicationUser>>();

        var user = new ApplicationUser("TestUser");
        await manager.CreateAsync(user);

        //Reset password for user without password
        var newPassword = "Pass123$";
        await manager.ResetPasswordAsync(user, newPassword, true, true);

        Assert.NotNull(user.PasswordHash);
        Assert.Null(user.PasswordLastSet);

        //强制首登改密时，不应生成无线认证凭据。
        Assert.Null(user.NtHash);
    }

    [Fact]
    public async Task UserResetPasswordWithOldPassword()
    {
        using var scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<ApplicationUser>>();
        manager.TimeProvider = new FrozenTimeProvider();
        manager.Options.Tokens.PasswordResetTokenProvider = "Static";
        manager.RegisterTokenProvider("Static", new StaticTokenProvider());

        var user = new ApplicationUser("TestUser");
        await manager.CreateAsync(user, "Pass123$"); //1st password
        await manager.ChangePasswordAsync(user, "Pass123$", "NewPass123$"); //2nd password

        //Reset password with old password
        var token = await manager.GeneratePasswordResetTokenAsync(user);
        var newPassword = "Pass123$"; //reuse 1st password
        var result = await manager.ResetPasswordAsync(user, token, newPassword);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task SetUpdateTimeWhenUpdate()
    {
        using IServiceScope scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<ApplicationUser>>();

        var user = new ApplicationUser("TestUser");
        await manager.CreateAsync(user);

        var utcNow = new DateTimeOffset(2023, 11, 4, 3, 50, 34, TimeSpan.Zero);
        manager.TimeProvider = new FrozenTimeProvider(utcNow);

        await manager.UpdateAsync(user);

        Assert.Equal(utcNow, user.WhenChanged);
    }

    [Fact]
    public async Task AddPasswordWillSetPasswordLastSetTime()
    {
        using IServiceScope scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser("TestUser");
        await manager.CreateAsync(user);

        IdentityResult result = await manager.AddPasswordAsync(user, "Password$1");
        Assert.True(result.Succeeded);
        Assert.NotNull(user.PasswordLastSet);
    }

    [Fact]
    public async Task UnlockUser()
    {
        using IServiceScope scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<ApplicationUser>>();
        var user = new ApplicationUser("TestUser");
        await manager.CreateAsync(user, "Pass123$");
        //调用AccessFailedAsync 5次以锁定用户。
        for (int i = 0; i < 5; i++)
        {
            await manager.AccessFailedAsync(user);
        }
        Assert.True(await manager.IsLockedOutAsync(user));

        await manager.UnlockUserAsync(user);
        Assert.Null(user.LockoutEnd);
        Assert.False(await manager.IsLockedOutAsync(user));
    }

    [Fact]
    public async Task RemovePassword()
    {
        using IServiceScope scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser("TestUser");
        await manager.CreateAsync(user, "Pass123$");

        IdentityResult result = await manager.RemovePasswordAsync(user);
        Assert.True(result.Succeeded);
        Assert.Null(user.PasswordLastSet);
    }

    [Fact]
    public async Task ChangePassword()
    {
        using IServiceScope scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<ApplicationUser>>();
        manager.PasswordLifetime.RememberPasswordHistory = 1;
        var user = new ApplicationUser("TestUser");
        await manager.CreateAsync(user, "Pass123$");

        IdentityResult result = await manager.ChangePasswordAsync(user, "Pass123$", "Pass1234$");
        Assert.True(result.Succeeded);

        //change password again with same old password will fail.
        result = await manager.ChangePasswordAsync(user, "Pass1234$", "Pass123$");
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task SetPhoneNumberWithInvalidFormat()
    {
        using IServiceScope scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<ApplicationUser>>();
        var user = new ApplicationUser("TestUser");
        await manager.CreateAsync(user);

        var result = await manager.SetPhoneNumberAsync(user, "1a234567890");
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task SetPhoneNumberAndConfirm()
    {
        using IServiceScope scope = serviceProvider.ServiceScopeFactory.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<ApplicationUser>>();
        var user = new ApplicationUser("TestUser");
        await manager.CreateAsync(user);

        var result = await manager.SetPhoneNumberAsync(user, "+8613812345678", true);
        Assert.True(result.Succeeded);
        Assert.Equal("+8613812345678", user.PhoneNumber);

        result = await manager.SetPhoneNumberAsync(user, null, true);
        Assert.True(result.Succeeded);
        Assert.Null(user.PhoneNumber);
        Assert.False(user.PhoneNumberConfirmed);
    }

}