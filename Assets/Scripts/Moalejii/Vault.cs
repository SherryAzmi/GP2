using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

/// <summary>
/// Encrypted files. Windows keeps the key (DPAPI): only this Windows user on this PC can open them, and a file copied
/// to another doctor's folder does not open either, because the owner is part of the key.
/// </summary>
internal static class Vault
{
    [StructLayout(LayoutKind.Sequential)] struct Blob { public int size; public IntPtr data; }
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref Blob input, string text, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptUnprotectData(ref Blob input, IntPtr text, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

    /// <summary>Accounts need Windows' key store. A headset without a PC works on its own, as before.</summary>
    public static bool Available => Application.platform is RuntimePlatform.WindowsEditor or RuntimePlatform.WindowsPlayer;

    static Blob Copy(byte[] b)
    {
        var x = new Blob { size = b.Length, data = Marshal.AllocHGlobal(Math.Max(1, b.Length)) };
        Marshal.Copy(b, 0, x.data, b.Length);
        return x;
    }

    static byte[] Run(bool lockIt, byte[] bytes, string owner)
    {
        Blob input = Copy(bytes), entropy = Copy(Encoding.UTF8.GetBytes("gp2-moalejii:" + owner)), output = default;
        try
        {
            const int noWindow = 1;
            bool ok = lockIt ? CryptProtectData(ref input, null, ref entropy, IntPtr.Zero, IntPtr.Zero, noWindow, out output)
                             : CryptUnprotectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, noWindow, out output);
            if (!ok) throw new CryptographicException("Windows could not " + (lockIt ? "lock" : "open") + " the file: " + Marshal.GetLastWin32Error());
            var result = new byte[output.size];
            Marshal.Copy(output.data, result, 0, output.size);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(input.data);
            Marshal.FreeHGlobal(entropy.data);
            if (output.data != IntPtr.Zero) LocalFree(output.data);
        }
    }

    public static void Write(string path, string text, string owner)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        byte[] locked = Run(true, Encoding.UTF8.GetBytes(text), owner);
        // Beside the file first, so a crash half-way never leaves a broken one.
        string temp = path + ".tmp";
        using (var f = new FileStream(temp, FileMode.Create, FileAccess.Write)) { f.Write(locked, 0, locked.Length); f.Flush(true); }
        if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
        else File.Move(temp, path);
    }

    /// <summary>The text, or null when there is no file or neither it nor its backup opens.</summary>
    public static string Read(string path, string owner)
    {
        foreach (var file in new[] { path, path + ".bak" })
        {
            if (!File.Exists(file)) continue;
            try { return Encoding.UTF8.GetString(Run(false, Bytes(file), owner)); }
            catch (Exception e) { Debug.LogWarning($"[Vault] {Path.GetFileName(file)}: {e.Message}"); }
        }
        return null;
    }

    static byte[] Bytes(string file)
    {
        for (int i = 0; ; i++)
            try { return File.ReadAllBytes(file); }
            catch (IOException) when (i < 3) { System.Threading.Thread.Sleep(50); } // another program has it open for a moment
    }

    /// <summary>Copies a file that exists but does not open, and its backup, before anything is written over them.</summary>
    public static void KeepDamaged(string path)
    {
        foreach (var file in new[] { path, path + ".bak" })
            if (File.Exists(file)) File.Copy(file, file + $".damaged-{DateTime.Now:yyyyMMdd_HHmmss_fff}", true);
    }

    public static void Delete(string path)
    {
        foreach (var file in new[] { path, path + ".bak", path + ".tmp" }) if (File.Exists(file)) File.Delete(file);
    }

    public static string FolderName(string owner)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(owner)), 0, 8).Replace("-", "").ToLowerInvariant();
    }
}
