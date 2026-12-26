using System;
using UnityEngine;

/// <summary>
/// Where this program keeps its files. Normally Unity's persistent data folder; tests set GP2_DATA so they can
/// never touch the clinic's real patients.
/// </summary>
public static class DataFolder
{
    public static string Path
    {
        get
        {
            string other = Environment.GetEnvironmentVariable("GP2_DATA");
            return string.IsNullOrEmpty(other) ? Application.persistentDataPath : other;
        }
    }
}
