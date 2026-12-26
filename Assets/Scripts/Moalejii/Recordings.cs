using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>
/// The knee-angle and wave / kick files. They are written line by line, so a crash loses nothing. With an account they
/// lie in the doctor's own folder and are encrypted as soon as they are finished.
/// </summary>
public static class Recordings
{
    /// <summary>Where a new recording is written.</summary>
    public static string Folder
    {
        get
        {
            string own = Moalejii.StoreFolder;
            string folder = Path.Combine(Moalejii.Configured && own != null ? own : DataFolder.Path, "Sessions");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    /// <summary>Encrypts finished recordings. Files still being written are left for the next time.</summary>
    public static void Seal()
    {
        if (!Moalejii.Configured || Moalejii.StoreFolder == null) return;
        foreach (var file in Directory.GetFiles(Folder, "*.csv"))
        {
            try
            {
                string text;
                using (var f = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                using (var r = new StreamReader(f)) text = r.ReadToEnd();
                Vault.Write(file + ".locked", text, Moalejii.DoctorId);
                if (Vault.Read(file + ".locked", Moalejii.DoctorId) == text) File.Delete(file);
            }
            catch (IOException) { } // still open
            catch (Exception e) { Debug.LogWarning("[Recordings] " + e.Message); }
        }
    }

    /// <summary>All lines of a recording, or an empty array.</summary>
    public static string[] Read(string name)
    {
        if (string.IsNullOrEmpty(name)) return Array.Empty<string>();
        try
        {
            string file = Path.Combine(Folder, Path.GetFileName(name));
            string text = null;
            if (File.Exists(file))
            {
                using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); // may still be written
                using var r = new StreamReader(f);
                text = r.ReadToEnd();
            }
            else if (Moalejii.Configured) text = Vault.Read(file + ".locked", Moalejii.DoctorId);
            return text == null ? Array.Empty<string>() : text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        }
        catch (IOException e) { Debug.LogWarning("[Recordings] " + e.Message); return Array.Empty<string>(); }
    }
}
