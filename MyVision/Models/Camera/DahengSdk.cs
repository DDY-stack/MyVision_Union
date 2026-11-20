using GxIAPINET;
using System;
using System.Collections.Generic;
using System.IO;

namespace MyVision.Models.Camera
{
    static class DahengSdk
    {
        static readonly object sync = new();
        static IGXFactory factory;

        public static IGXFactory Factory
        {
            get
            {
                lock (sync)
                {
                    if (factory == null)
                    {
                        EnsureNativePath();
                        var instance = IGXFactory.GetInstance();
                        instance.Init();
                        factory = instance;
                    }
                    return factory;
                }
            }
        }

        public static List<IGXDeviceInfo> EnumDevices()
        {
            lock (sync)
            {
                var devices = new List<IGXDeviceInfo>();
                Factory.UpdateAllDeviceList(1000, devices);
                return devices;
            }
        }

        static void EnsureNativePath()
        {
            string architecture = Environment.Is64BitProcess ? "Win64" : "Win32";
            var roots = new List<string>();
            string development = Environment.GetEnvironmentVariable("GALAXY_SDK_DEVELOPMENT");
            if (!string.IsNullOrWhiteSpace(development))
                roots.Add(Path.GetFullPath(Path.Combine(development, "..")));
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Daheng Imaging", "GalaxySDK"));
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Daheng Imaging", "GalaxySDK"));

            foreach (string root in roots)
            {
                string runtime = Path.Combine(root, "APIDll", architecture);
                if (!File.Exists(Path.Combine(runtime, "GxIAPI.dll")))
                    continue;
                string path = Environment.GetEnvironmentVariable("PATH") ?? "";
                if (Array.FindIndex(path.Split(';'), p =>
                    string.Equals(p.TrimEnd('\\'), runtime, StringComparison.OrdinalIgnoreCase)) < 0)
                    Environment.SetEnvironmentVariable("PATH", runtime + ";" + path);
                return;
            }
        }
    }
}
