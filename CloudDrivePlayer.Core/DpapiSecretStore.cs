using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace CloudDrivePlayer.Core;

public sealed class DpapiSecretStore
{
    [StructLayout(LayoutKind.Sequential)] private struct DataBlob { public int Length; public IntPtr Data; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool CryptProtectData(ref DataBlob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);
    [DllImport("crypt32.dll", SetLastError = true)] private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);

    public void Save(string path, string secret)
    {
        var bytes = Encoding.UTF8.GetBytes(secret);
        var input = ToBlob(bytes);
        try
        {
            if (!CryptProtectData(ref input, "CloudDrivePlayer", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var output)) throw new CryptographicException(Marshal.GetLastWin32Error());
            try
            {
                var protectedBytes = new byte[output.Length];
                Marshal.Copy(output.Data, protectedBytes, 0, output.Length);
                var fullPath = Path.GetFullPath(path);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                var temporary = fullPath + ".tmp";
                try
                {
                    File.WriteAllBytes(temporary, protectedBytes);
                    if (File.Exists(fullPath)) File.Replace(temporary, fullPath, null);
                    else File.Move(temporary, fullPath);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            finally { LocalFree(output.Data); }
        }
        finally { Marshal.FreeHGlobal(input.Data); }
    }

    public string Load(string path)
    {
        var input = ToBlob(File.ReadAllBytes(path));
        try
        {
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var output)) throw new CryptographicException(Marshal.GetLastWin32Error());
            try { var bytes = new byte[output.Length]; Marshal.Copy(output.Data, bytes, 0, output.Length); return Encoding.UTF8.GetString(bytes); }
            finally { LocalFree(output.Data); }
        }
        finally { Marshal.FreeHGlobal(input.Data); }
    }

    private static DataBlob ToBlob(byte[] bytes)
    {
        var pointer = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, pointer, bytes.Length);
        return new DataBlob { Length = bytes.Length, Data = pointer };
    }
}
