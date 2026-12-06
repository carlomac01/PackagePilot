// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

// A stand-in "Contoso Viewer" product for testing PackagePilot packages on real Intune devices. One executable plays
// four parts, chosen by its file name:
//   ContosoSetup*.exe  - the installer   (/S silent, /LOG=<file>, /LICENSE=<key>, /EXITCODE=<n>, /FAIL=<n>,
//                                          /ROOT=<folder> and /HKCU for a local test without admin rights)
//   Uninstall.exe      - the uninstaller (/S silent, /HKCU)
//   ContosoViewer.exe  - a small window, so "close running apps" can be seen working
//   ContosoAgent.exe   - a Windows service ("ContosoTestAgent"), so service steps can be tested
// Built with the .NET Framework compiler that ships with Windows (see New-IntuneLab.ps1); C# 5 only.
// Define V2 to build version 2.0.

using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.ServiceProcess;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

#if V2
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]
#else
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
#endif
[assembly: AssemblyProduct("Contoso Viewer (PackagePilot test app)")]
[assembly: AssemblyCompany("Contoso Ltd (fictional)")]

internal static class Program
{
#if V2
    private static readonly string Version = "2.0";
#else
    private static readonly string Version = "1.0";
#endif
    private const string ProductKey = "ContosoViewerPPTest";
    private const string ServiceName = "ContosoTestAgent";
    private static string logFile;

    [STAThread]
    private static int Main(string[] args)
    {
        var name = Path.GetFileNameWithoutExtension(Assembly.GetExecutingAssembly().Location).ToLowerInvariant();
        try
        {
            if (name.StartsWith("contosoagent")) { ServiceBase.Run(new AgentService()); return 0; }
            if (name.StartsWith("contosoviewer")) { return RunViewer(); }
            if (name.StartsWith("uninstall")) { return Uninstall(args); }
            return Install(args);
        }
        catch (Exception ex)
        {
            Log("ERROR: " + ex.Message);
            Console.Error.WriteLine(ex.Message);
            return 1603;
        }
    }

    private static string Arg(string[] args, string name)
    {
        foreach (var a in args)
        {
            if (a.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase)) { return a.Substring(name.Length + 1).Trim('"'); }
        }
        return null;
    }

    private static bool Flag(string[] args, string name)
    {
        foreach (var a in args) { if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) { return true; } }
        return false;
    }

    private static void Log(string message)
    {
        var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  [Contoso " + Version + "] " + message;
        Console.WriteLine(line);
        if (logFile == null) { return; }
        try { File.AppendAllText(logFile, line + Environment.NewLine); } catch (IOException) { }
    }

    private static string InstallDir(string[] args)
    {
        var root = Arg(args, "/ROOT") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return Path.Combine(root, "Contoso Viewer");
    }

    private static string DataDir(string[] args)
    {
        var root = Arg(args, "/ROOT") ?? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        return Path.Combine(root, "Contoso", "Viewer");
    }

    private static RegistryKey UninstallRoot(bool user)
    {
        var hive = RegistryKey.OpenBaseKey(user ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);
        return hive.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
    }

    private static int Install(string[] args)
    {
        logFile = Arg(args, "/LOG");
        Log("Setup started: " + string.Join(" ", args).Replace(Arg(args, "/LICENSE") ?? "\u0000", "***"));
        if (!Flag(args, "/S"))
        {
            Console.Error.WriteLine("This test installer only runs silently. Use /S.");
            return 2;
        }

        var fail = Arg(args, "/FAIL");
        if (fail != null)
        {
            Log("Failing on purpose with exit code " + fail + " (/FAIL).");
            return int.Parse(fail);
        }

        var user = Flag(args, "/HKCU");
        var dir = InstallDir(args);
        var data = DataDir(args);
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(data, "Cache"));

        // Copying over a running viewer or agent fails, as it would with a real product: the package's
        // "close apps" and "stop services" steps must run first.
        var self = Assembly.GetExecutingAssembly().Location;
        foreach (var target in new[] { "ContosoViewer.exe", "ContosoAgent.exe", "Uninstall.exe" })
        {
            Log("Copying " + target);
            File.Copy(self, Path.Combine(dir, target), true);
        }
        File.WriteAllText(Path.Combine(dir, "version.txt"), Version);
        File.WriteAllText(Path.Combine(data, "Cache", "cache-version.txt"), Version);
        if (Version == "1.0") { File.WriteAllText(Path.Combine(data, "Cache", "stale-v1.tmp"), "Left behind by version 1.0 on purpose."); }

        var licence = Arg(args, "/LICENSE");
        if (!string.IsNullOrEmpty(licence))
        {
            File.WriteAllText(Path.Combine(dir, "licence.dat"), licence);
            Log("Licence key written (" + licence.Length + " characters).");
        }

        using (var root = UninstallRoot(user))
        using (var key = root.CreateSubKey(ProductKey))
        {
            var uninstaller = Path.Combine(dir, "Uninstall.exe");
            key.SetValue("DisplayName", "Contoso Viewer");
            key.SetValue("DisplayVersion", Version);
            key.SetValue("Publisher", "Contoso Ltd");
            key.SetValue("InstallLocation", dir);
            key.SetValue("DisplayIcon", Path.Combine(dir, "ContosoViewer.exe"));
            key.SetValue("UninstallString", "\"" + uninstaller + "\"" + (user ? " /HKCU" : string.Empty));
            key.SetValue("QuietUninstallString", "\"" + uninstaller + "\" /S" + (user ? " /HKCU" : string.Empty));
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        Log("Registered in Installed apps as Contoso Viewer " + Version + ".");

        if (!user)
        {
            var bin = "\"" + Path.Combine(dir, "ContosoAgent.exe") + "\"";
            if (Sc("query " + ServiceName) == 0)
            {
                Sc("config " + ServiceName + " binPath= " + Quote(bin) + " start= demand");
            }
            else
            {
                Sc("create " + ServiceName + " binPath= " + Quote(bin) + " start= demand DisplayName= \"Contoso Test Agent (PackagePilot)\"");
            }
            Log("Service " + ServiceName + " registered (not started; the package starts it).");
        }

        var exit = Arg(args, "/EXITCODE");
        var code = exit == null ? 0 : int.Parse(exit);
        Log("Setup finished, exit code " + code + ".");
        return code;
    }

    private static string Quote(string value) { return "\"" + value.Replace("\"", "\\\"") + "\""; }

    private static int Sc(string arguments)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using (var p = Process.Start(info))
        {
            p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode;
        }
    }

    private static int Uninstall(string[] args)
    {
        var dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        var user = Flag(args, "/HKCU");
        var logFolder = user ? Path.GetTempPath() : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Contoso", "Viewer");
        Directory.CreateDirectory(logFolder);
        logFile = Path.Combine(logFolder, "uninstall.log");
        Log("Uninstall started: " + string.Join(" ", args));
        if (!Flag(args, "/S"))
        {
            Console.Error.WriteLine("This test uninstaller only runs silently. Use /S.");
            return 2;
        }

        if (!user)
        {
            Sc("stop " + ServiceName);
            Thread.Sleep(1500);
            Sc("delete " + ServiceName);
        }
        foreach (var p in Process.GetProcessesByName("ContosoViewer")) { try { p.Kill(); p.WaitForExit(5000); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }

        using (var root = UninstallRoot(user)) { root.DeleteSubKeyTree(ProductKey, false); }
        foreach (var file in Directory.GetFiles(dir))
        {
            if (!file.EndsWith("Uninstall.exe", StringComparison.OrdinalIgnoreCase)) { try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        // The data folder (Cache) is left behind on purpose, as many real uninstallers do; the package's
        // "delete folders" step cleans it up. The install folder goes once this process has exited.
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c ping -n 3 127.0.0.1 >nul & rd /s /q \"" + dir + "\"") { UseShellExecute = false, CreateNoWindow = true };
        Process.Start(info);
        Log("Uninstall finished.");
        return 0;
    }

    private static int RunViewer()
    {
        Application.EnableVisualStyles();
        var form = new Form { Text = "Contoso Viewer " + Version + " (PackagePilot test)", Width = 460, Height = 180, StartPosition = FormStartPosition.CenterScreen };
        form.Controls.Add(new Label { Text = "This window stands in for a running app.\r\nInstalling a newer package should close it.", Dock = DockStyle.Fill, TextAlign = System.Drawing.ContentAlignment.MiddleCenter });
        Application.Run(form);
        return 0;
    }

    private sealed class AgentService : ServiceBase
    {
        private System.Threading.Timer timer;

        public AgentService() { ServiceName = Program.ServiceName; }

        protected override void OnStart(string[] args)
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Contoso", "Viewer");
            timer = new System.Threading.Timer(delegate
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    File.WriteAllText(Path.Combine(folder, "agent-heartbeat.txt"), Version + " " + DateTime.Now.ToString("s"));
                }
                catch (IOException) { }
            }, null, 0, 10000);
        }

        protected override void OnStop() { if (timer != null) { timer.Dispose(); } }
    }
}
