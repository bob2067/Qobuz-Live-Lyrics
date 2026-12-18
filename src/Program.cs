using System;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Qobuz Lyrics")]
[assembly: AssemblyDescription("Synced lyrics for the song playing in Qobuz")]
[assembly: AssemblyProduct("Qobuz Lyrics")]
[assembly: AssemblyCopyright("Copyright (c) 2026 Qobuz Lyrics contributors. MIT License.")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace QobuzLyrics
{
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            bool demo = Array.IndexOf(args, "--demo") >= 0;
            bool created;
            using (Mutex single = new Mutex(true, demo ? "QobuzLyrics-demo-instance" : "QobuzLyrics-single-instance", out created))
            {
                if (!created)
                {
                    MessageBox.Show("Qobuz Lyrics is already running.", "Qobuz Lyrics", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                try { if (Environment.OSVersion.Platform == PlatformID.Win32NT) SetProcessDPIAware(); } catch (Exception) { }
                try
                {
                    // Let Windows pick the TLS version; only force TLS 1.2 on if an old default leaves it out.
                    SecurityProtocolType sp = ServicePointManager.SecurityProtocol;
                    if (sp != (SecurityProtocolType)0 && (sp & SecurityProtocolType.Tls12) == 0)
                        ServicePointManager.SecurityProtocol = sp | SecurityProtocolType.Tls12;
                }
                catch (Exception) { }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    MessageBox.Show("Something went wrong:\r\n\r\n" + e.Exception.Message, "Qobuz Lyrics", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                };
                Application.Run(new LyricsForm(demo));
            }
        }
    }
}
