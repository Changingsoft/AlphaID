using AlphaIdPlatform.Identity;
using IdSubjects;
using IdSubjects.DirectoryLogon;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace AdminWebApp.Areas.UserManagement.Pages.Detail.Account;

public class DirectoryAccountsModel(
    UserManager<NaturalPerson> personManager,
    DirectoryAccountManager<NaturalPerson> directoryAccountManager,
    IStringLocalizer<SharedResource> localizer)
    : PageModel
{
    public NaturalPerson Person { get; set; } = null!;

    public IEnumerable<DirectoryAccount> LogonAccounts { get; set; } = null!;

    /// <summary>
    /// 解除关联操作后返回列表页显示的一次性提示。
    /// </summary>
    [TempData]
    public string? ResultMessage { get; set; }

    public async Task<IActionResult> OnGetAsync(string anchor)
    {
        NaturalPerson? person = await personManager.FindByIdAsync(anchor);
        if (person == null)
            return NotFound();

        Person = person;
        LogonAccounts = directoryAccountManager.GetLogonAccounts(Person);
        return Page();
    }

    /// <summary>
    /// 解除该用户与托管账户的关联关系。仅删除本系统中的关联记录，目录服务中的账号不会被删除，
    /// 之后仍可通过「绑定已有账户」重新关联。
    /// </summary>
    public async Task<IActionResult> OnPostUnlinkAsync(
        string anchor,
        int serviceId,
        string objectId,
        CancellationToken cancellationToken)
    {
        NaturalPerson? person = await personManager.FindByIdAsync(anchor);
        if (person == null)
            return NotFound();

        // 只允许解除属于当前用户的关联，避免通过构造参数解除其他用户的托管账户。
        DirectoryAccount? account = directoryAccountManager.GetLogonAccounts(person)
            .FirstOrDefault(a => a.ServiceId == serviceId && a.ObjectId == objectId);
        if (account == null)
            return NotFound();

        IdOperationResult result = await directoryAccountManager.UnlinkAccount(account);
        ResultMessage = result.Succeeded
            ? localizer["Directory account unlinked."]
            : localizer["Unlink failed: {0}", string.Join("; ", result.Errors)];
        return RedirectToPage("DirectoryAccounts", new { anchor });
    }
}