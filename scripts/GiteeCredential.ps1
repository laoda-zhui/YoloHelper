function Initialize-YoloHelperGiteeCredentialStore {
    if (-not $IsWindows) { throw 'Credential Manager storage is available on Windows.' }
    if ('YoloHelper.Release.WindowsCredential' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;

namespace YoloHelper.Release;

public static class WindowsCredential
{
    private const uint Generic = 1;
    // CRED_PERSIST_LOCAL_MACHINE persists for this Windows user on this machine.
    private const uint LocalMachine = 2;
    private const int NotFound = 1168;
    private const int MaxBlobBytes = 2560;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public string UserName;
    }

    [DllImport("Advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("Advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("Advapi32.dll")]
    private static extern void CredFree(IntPtr credential);

    public static string Read(string target)
    {
        if (!CredRead(target, Generic, 0, out IntPtr entry))
        {
            int error = Marshal.GetLastWin32Error();
            if (error == NotFound) return null;
            throw new Win32Exception(error);
        }

        try
        {
            Credential credential = Marshal.PtrToStructure<Credential>(entry);
            uint length = credential.CredentialBlobSize;
            if (length == 0 || length > MaxBlobBytes || length % sizeof(char) != 0 || credential.CredentialBlob == IntPtr.Zero)
                throw new InvalidOperationException("Stored Gitee credential has an invalid format. Run -StoreCredential to replace it.");
            string secret = Marshal.PtrToStringUni(credential.CredentialBlob, (int)length / sizeof(char));
            return secret;
        }
        finally { CredFree(entry); }
    }

    public static void Write(string target, string username, SecureString secret)
    {
        if (secret.Length == 0 || secret.Length > MaxBlobBytes / sizeof(char))
            throw new ArgumentException("Enter a valid Gitee personal access token.");
        IntPtr buffer = Marshal.SecureStringToCoTaskMemUnicode(secret);
        try
        {
            var credential = new Credential
            {
                Type = Generic, TargetName = target, UserName = username, Persist = LocalMachine,
                CredentialBlob = buffer, CredentialBlobSize = (uint)(secret.Length * sizeof(char))
            };
            if (!CredWrite(ref credential, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(buffer); }
    }
}
'@
}

function Read-YoloHelperGiteeCredential {
    Initialize-YoloHelperGiteeCredentialStore
    [YoloHelper.Release.WindowsCredential]::Read('YoloHelper:Gitee:laodazhui/yolo-helper')
}

function Save-YoloHelperGiteeCredential {
    Initialize-YoloHelperGiteeCredentialStore
    $secret = Read-Host -Prompt 'Gitee personal access token for laodazhui (input hidden)' -AsSecureString
    if ($null -eq $secret) { throw 'A Gitee personal access token is required.' }
    try {
        [YoloHelper.Release.WindowsCredential]::Write('YoloHelper:Gitee:laodazhui/yolo-helper', 'laodazhui', $secret)
    } finally { $secret.Dispose() }
    Write-Host 'Saved the Gitee token in Windows Credential Manager for the current user.'
}
