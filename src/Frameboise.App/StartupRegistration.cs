using System;
using System.Reflection;
using Microsoft.Win32;
using SwissTechKnife.Sdk;

namespace Frameboise.App
{
    /// <summary>"Start with Windows": the app's own value in the user's Run key. The registry is the truth, so nothing else keeps it.</summary>
    internal static class StartupRegistration
    {
        public const string Argument = "--startup";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "Frameboise";

        private static string Executable => Assembly.GetExecutingAssembly().Location;

        public static bool IsEnabled
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    return key?.GetValue(ValueName) is string value && value.IndexOf(Executable, StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
        }

        public static void Set(bool enabled, IModuleLog log)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (enabled)
                    {
                        key.SetValue(ValueName, "\"" + Executable + "\" " + Argument);
                    }
                    else
                    {
                        key.DeleteValue(ValueName, throwOnMissingValue: false);
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is System.IO.IOException || ex is System.Security.SecurityException)
            {
                log.Error("Could not change the start with Windows", ex);
            }
        }
    }
}
