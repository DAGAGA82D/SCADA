using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Scada.Server.Operations;

// 存放初始密碼的檔案，只允許目前使用者、SYSTEM 與系統管理員存取。
// ACL（存取控制清單）是 Windows 記錄「誰能對檔案做什麼」的清單。
static class PrivateFile
{
    // 建立檔案時就套用權限。若先建立再修改，中間會有一小段時間別人能讀。
    public static FileStream Create(string path) => OperatingSystem.IsWindows()
        ? new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None,
            4096, FileOptions.None, OwnerOnly())
        : new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

    public static void Restrict(string path)
    {
        if (OperatingSystem.IsWindows()) new FileInfo(path).SetAccessControl(OwnerOnly());
    }

    [SupportedOSPlatform("windows")]
    static FileSecurity OwnerOnly()
    {
        var security = new FileSecurity();
        // 不繼承資料夾權限，也不保留已繼承的項目，否則資料夾若開放給他人，密碼檔也會跟著開放。
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var user = WindowsIdentity.GetCurrent();
        SecurityIdentifier[] allowed =
        [
            user.User!,
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null)
        ];
        foreach (var sid in allowed)
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
        return security;
    }
}
