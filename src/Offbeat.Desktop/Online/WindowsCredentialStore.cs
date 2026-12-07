using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Offbeat.Game.Online;

namespace Offbeat.Desktop.Online
{
    /// <summary>
    /// Secrets in Windows Credential Manager (generic credentials, persisted for this Windows user, encrypted by Windows).
    /// They show under "Windows Credentials" with the key as their name.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed partial class WindowsCredentialStore : ICredentialStore
    {
        private const int cred_type_generic = 1;
        private const int cred_persist_local_machine = 2;
        private const int error_not_found = 1168;

        public string? Read(string key)
        {
            if (!CredReadW(key, cred_type_generic, 0, out nint pointer))
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == error_not_found)
                    return null;
                throw new Win32Exception(error);
            }

            try
            {
                var credential = Marshal.PtrToStructure<CREDENTIAL>(pointer);
                if (credential.CredentialBlobSize == 0 || credential.CredentialBlob == 0)
                    return string.Empty;

                byte[] blob = new byte[credential.CredentialBlobSize];
                Marshal.Copy(credential.CredentialBlob, blob, 0, blob.Length);
                return Encoding.UTF8.GetString(blob);
            }
            finally
            {
                CredFree(pointer);
            }
        }

        public void Write(string key, string secret)
        {
            ArgumentNullException.ThrowIfNull(secret);
            byte[] blob = Encoding.UTF8.GetBytes(secret);
            nint blobPointer = Marshal.AllocHGlobal(blob.Length);
            nint target = Marshal.StringToHGlobalUni(key);
            nint user = Marshal.StringToHGlobalUni("Offbeat");

            try
            {
                Marshal.Copy(blob, 0, blobPointer, blob.Length);
                var credential = new CREDENTIAL
                {
                    Type = cred_type_generic,
                    TargetName = target,
                    CredentialBlobSize = blob.Length,
                    CredentialBlob = blobPointer,
                    Persist = cred_persist_local_machine,
                    UserName = user,
                };

                if (!CredWriteW(ref credential, 0))
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            finally
            {
                // Don't leave the secret lying in freed memory.
                Marshal.Copy(new byte[blob.Length], 0, blobPointer, blob.Length);
                Marshal.FreeHGlobal(blobPointer);
                Marshal.FreeHGlobal(target);
                Marshal.FreeHGlobal(user);
            }
        }

        public void Delete(string key)
        {
            if (!CredDeleteW(key, cred_type_generic, 0))
            {
                int error = Marshal.GetLastPInvokeError();
                if (error != error_not_found)
                    throw new Win32Exception(error);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CREDENTIAL
        {
            public int Flags;
            public int Type;
            public nint TargetName;
            public nint Comment;
            public long LastWritten;
            public int CredentialBlobSize;
            public nint CredentialBlob;
            public int Persist;
            public int AttributeCount;
            public nint Attributes;
            public nint TargetAlias;
            public nint UserName;
        }

        [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CredReadW(string target, int type, int flags, out nint credential);

        [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CredWriteW(ref CREDENTIAL credential, int flags);

        [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CredDeleteW(string target, int type, int flags);

        [LibraryImport("advapi32.dll", EntryPoint = "CredFree")]
        private static partial void CredFree(nint buffer);
    }
}
