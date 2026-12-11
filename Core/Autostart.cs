using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace Watted.Core
{
    /// <summary>
    /// Autostart przez Harmonogram zadań. Klucz Run w rejestrze NIE uruchamia programów
    /// wymagających administratora, więc tworzymy zadanie "przy logowaniu" z najwyższymi
    /// uprawnieniami (bez pytania UAC) i bez blokady na zasilaniu bateryjnym.
    /// </summary>
    public static class Autostart
    {
        private const string TaskName = "Watted";
        public const string Argument = "--autostart";

        public static bool IsEnabled()
        {
            try { return RunSchtasks($"/Query /TN \"{TaskName}\"") == 0; }
            catch { return false; }
        }

        public static bool Enable()
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;

            var user = WindowsIdentity.GetCurrent().Name;
            var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>Uruchamia Watted po zalogowaniu.</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{SecurityElement.Escape(user)}</UserId>
      <Delay>PT5S</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{SecurityElement.Escape(user)}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{SecurityElement.Escape(exe)}</Command>
      <Arguments>{Argument}</Arguments>
    </Exec>
  </Actions>
</Task>";

            var tmp = Path.Combine(Path.GetTempPath(), "watted_task.xml");
            try
            {
                File.WriteAllText(tmp, xml, Encoding.Unicode);
                return RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{tmp}\" /F") == 0;
            }
            catch (Exception ex)
            {
                Log.Write("Autostart enable", ex);
                return false;
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        }

        public static bool Disable()
        {
            try { return RunSchtasks($"/Delete /TN \"{TaskName}\" /F") == 0 || !IsEnabled(); }
            catch (Exception ex) { Log.Write("Autostart disable", ex); return false; }
        }

        private static int RunSchtasks(string args)
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return -1;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit(10_000);
            return p.HasExited ? p.ExitCode : -1;
        }
    }
}
