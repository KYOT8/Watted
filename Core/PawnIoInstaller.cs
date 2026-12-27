using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

namespace Watted.Core
{
    /// <summary>
    /// Instaluje sterownik PawnIO bez udziału użytkownika (poza jednym kliknięciem).
    /// Kolejność: kopia PawnIO_setup.exe obok Watted.exe (wersja przenośna) → pobranie oficjalnego
    /// instalatora z GitHuba. Przed uruchomieniem sprawdzany jest podpis cyfrowy pliku.
    /// </summary>
    public static class PawnIoInstaller
    {
        public const string DownloadUrl = "https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe";
        private const string FileName = "PawnIO_setup.exe";
        /// <summary>Kod instalatora PawnIO: gotowe, ale potrzebne ponowne uruchomienie komputera.</summary>
        internal const int RestartNeeded = 3010;

        public static async Task<(bool ok, string message)> InstallAsync(IProgress<string>? progress = null)
        {
            try
            {
                string? setup = FindLocalCopy();
                bool downloaded = false;

                if (setup == null)
                {
                    progress?.Report(Loc.T("PawnDownloading"));
                    setup = Path.Combine(Path.GetTempPath(), "Watted_" + FileName);
                    using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) })
                    {
                        http.DefaultRequestHeaders.UserAgent.ParseAdd("Watted");
                        var bytes = await http.GetByteArrayAsync(DownloadUrl).ConfigureAwait(false);
                        await File.WriteAllBytesAsync(setup, bytes).ConfigureAwait(false);
                    }
                    downloaded = true;
                }

                progress?.Report(Loc.T("PawnChecking"));
                if (!IsTrustedSignature(setup, out var signer))
                {
                    Log.Write($"PawnIO: niezaufany podpis ({signer ?? "brak"})");
                    return (false, Loc.T("PawnBadSig"));
                }
                Log.Write($"PawnIO: podpis OK ({signer})");

                progress?.Report(Loc.T("PawnInstalling"));
                var psi = new ProcessStartInfo(setup, "-install -silent")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                bool restart = false;
                using (var p = Process.Start(psi))
                {
                    if (p == null) return (false, Loc.T("PawnStartFail"));
                    await p.WaitForExitAsync().ConfigureAwait(false);
                    Log.Write($"PawnIO setup exit code: {p.ExitCode}");
                    restart = p.ExitCode == RestartNeeded;
                }

                if (downloaded) { try { File.Delete(setup); } catch { } }

                return SystemChecks.IsPawnIoInstalled()
                    ? (true, Loc.T(restart ? "PawnOkRestart" : "PawnOk"))
                    : (false, Loc.T("PawnNotVisible"));
            }
            catch (Exception ex)
            {
                Log.Write("PawnIO install", ex);
                return (false, Loc.T("PawnFail") + ex.Message);
            }
        }

        private static string? FindLocalCopy()
        {
            try
            {
                var dir = Path.GetDirectoryName(Environment.ProcessPath);
                if (dir == null) return null;
                var path = Path.Combine(dir, FileName);
                return File.Exists(path) ? path : null;
            }
            catch { return null; }
        }

        // ---------------------------------------------------- weryfikacja podpisu (WinVerifyTrust)

        private static bool IsTrustedSignature(string path, out string? signer)
        {
            signer = null;
            try
            {
#pragma warning disable SYSLIB0057
                using var cert = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
                signer = cert.Subject;
            }
            catch { /* brak podpisu */ }

            // Oficjalny instalator jest podpisany certyfikatem "CN=namazso.eu, O=namazso"
            if (signer == null || !signer.Contains("namazso", StringComparison.OrdinalIgnoreCase)) return false;
            return VerifyTrust(path) == 0;
        }

        private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        [StructLayout(LayoutKind.Sequential)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            public IntPtr pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, IntPtr pWVTData);

        private static int VerifyTrust(string path)
        {
            IntPtr pPath = IntPtr.Zero, pFile = IntPtr.Zero, pData = IntPtr.Zero;
            try
            {
                pPath = Marshal.StringToHGlobalUni(path);
                var fileInfo = new WINTRUST_FILE_INFO
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                    pcwszFilePath = pPath,
                };
                pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
                Marshal.StructureToPtr(fileInfo, pFile, false);

                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    dwUIChoice = 2,          // WTD_UI_NONE
                    fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                    dwUnionChoice = 1,       // WTD_CHOICE_FILE
                    pFile = pFile,
                    dwStateAction = 0,       // WTD_STATEACTION_IGNORE
                    dwProvFlags = 0x00000080 // WTD_REVOCATION_CHECK_NONE
                };
                pData = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_DATA>());
                Marshal.StructureToPtr(data, pData, false);

                var action = GenericVerifyV2;
                return WinVerifyTrust(IntPtr.Zero, ref action, pData);
            }
            catch (Exception ex)
            {
                Log.Write("WinVerifyTrust", ex);
                return -1;
            }
            finally
            {
                if (pData != IntPtr.Zero) Marshal.FreeHGlobal(pData);
                if (pFile != IntPtr.Zero) Marshal.FreeHGlobal(pFile);
                if (pPath != IntPtr.Zero) Marshal.FreeHGlobal(pPath);
            }
        }
    }
}
