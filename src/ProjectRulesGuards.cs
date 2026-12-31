using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LocalSweep;

internal static partial class ProjectRules
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string filename,uint access,FileShare share,
        nint security,FileMode disposition,uint flags,nint template);

    internal static bool Free(string path,bool directory)
    {
        // Probe only. No delete disposition and no writes. Exclusive access also
        // detects a working directory and mapped modules without a visible handle.
        const uint deleteAccess=0x10000,writeData=2,openReparsePoint=0x200000,
            backupSemantics=0x2000000,noRecall=0x100000;
        using var handle=CreateFileW(@"\\?\"+path,directory ? deleteAccess : deleteAccess|writeData,
            FileShare.None,0,FileMode.Open,openReparsePoint|backupSemantics|noRecall,0);
        return !handle.IsInvalid;
    }

    // Only a scan-local snapshot. Do not persist command lines or surface them in
    // diagnostics. At the operation boundary obtain a new snapshot.
    private static string[]? ProcessPaths()
    {
        var paths=new List<string>();
        object? locator=null,service=null,rows=null;
        try
        {
            var type=Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (type==null || (locator=Activator.CreateInstance(type))==null) return null;
            service=((dynamic)locator).ConnectServer(".",@"root\cimv2");
            // The scripting collection must be rewindable for .NET's IEnumVARIANT.
            rows=((dynamic)service).ExecQuery("SELECT ProcessId, ExecutablePath, CommandLine FROM Win32_Process","WQL",0);
            foreach (object row in (dynamic)rows)
            {
                try
                {
                    dynamic fields=((dynamic)row).Properties_;
                    try
                    {
                        object? Read(string name)
                        {
                            dynamic property=fields.Item(name);
                            try { return property.Value; }
                            finally { Marshal.ReleaseComObject(property); }
                        }
                        if (Convert.ToInt32(Read("ProcessId"))==Environment.ProcessId) continue;
                        if (Read("ExecutablePath") is string exe && exe.Length!=0) paths.Add(exe);
                        if (Read("CommandLine") is string command && command.Length!=0) paths.Add(command.Replace('/','\\'));
                    }
                    finally { Marshal.ReleaseComObject(fields); }
                }
                finally { Marshal.ReleaseComObject(row); }
            }
            return paths.ToArray();
        }
        catch (Exception e) when (ExtendedRules.ReadFailure(e) || e is COMException or InvalidCastException
            or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return null; }
        finally
        {
            if (rows!=null) Marshal.ReleaseComObject(rows);
            if (service!=null) Marshal.ReleaseComObject(service);
            if (locator!=null) Marshal.ReleaseComObject(locator);
        }
    }

    private static bool NamesPath(string[] processes,string target)
    {
        foreach (string command in processes)
        {
            for (int i=command.IndexOf(target,Ignore);i>=0;i=command.IndexOf(target,i+target.Length,Ignore))
            {
                int end=i+target.Length;
                if (end==command.Length || (!char.IsLetterOrDigit(command[end]) && command[end] is not ('-' or '_' or '.')))
                    return true;
            }
        }
        return false;
    }

    internal static bool NodeIdle(string root) => ProcessPaths() is { Length:>0 } paths &&
        !NamesPath(paths,root) && !paths.Any(p=>p.EndsWith(@"\node.exe",Ignore) ||
            p.EndsWith(@"\pnpm.exe",Ignore) || p.EndsWith(@"\npm.exe",Ignore));

    internal static bool UpdateIdle(string root) => ProcessPaths() is { Length:>0 } paths &&
        !NamesPath(paths,root) && !paths.Any(p=>p.EndsWith(@"\NVIDIA App.exe",Ignore));

    private static bool Exists(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static bool Untracked(string project,string target)
    {
        for (DirectoryInfo? dir=new(project);dir!=null;dir=dir.Parent)
        {
            string root=dir.FullName;
            if (Exists(Path.Combine(root,".hg")) || Exists(Path.Combine(root,".svn"))) return false;
            string repo=Path.Combine(root,".git");
            if (!Exists(repo)) continue;
            // A worktree pointer, an unreadable index or a concurrent index
            // update cannot prove that a directory contains no tracked files.
            if (!Directory.Exists(repo) || !FileInventory.AllowedFolder(repo) ||
                Exists(Path.Combine(repo,"index.lock")) || FileIdentity.Inspect(Path.Combine(repo,"index"))==null)
                return false;
            var git=GitExecutable();
            if (git==null) return false;
            string? top=Git(git,root,"rev-parse","--show-toplevel");
            if (top==null || !top.TrimEnd('\r','\n').Replace('/','\\').Equals(root,Ignore)) return false;
            string relative=Path.GetRelativePath(root,target).Replace('\\','/');
            return Git(git,root,"ls-files","-z","--",":(top,literal,icase)"+relative)=="";
        }
        return true;
    }

    private static string? GitExecutable()
    {
        // Do not run a program supplied by the project or its current directory.
        var paths=new List<string>{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"Git\cmd\git.exe")};
        if (!ExtendedRules.Administrator())
        {
            var roots=RuleRoots.Current;
            paths.Add(Path.Combine(roots.Local,@"Programs\Git\cmd\git.exe"));
            paths.Add(Path.Combine(roots.Profile,@".vscode\Git\cmd\git.exe"));
        }
        // Git for Windows distributes hard-linked command aliases. Never use
        // this exception for a cleanup candidate.
        return paths.FirstOrDefault(path=>ExtendedRules.Folder(Path.GetDirectoryName(path)!) &&
            File.Exists(path) && (File.GetAttributes(path)&FileInventory.Skip)==0 &&
            FileVersionInfo.GetVersionInfo(path).ProductName=="Git");
    }

    private static string? Git(string git,string root,params string[] arguments)
    {
        var start=new ProcessStartInfo(git)
        {
            WorkingDirectory=Environment.SystemDirectory,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8
        };
        foreach (var name in start.Environment.Keys.Where(k=>k.StartsWith("GIT_",Ignore)).ToArray())
            start.Environment.Remove(name);
        start.Environment["GIT_CONFIG_NOSYSTEM"]="1";
        start.Environment["GIT_CONFIG_GLOBAL"]="NUL";
        start.Environment["GIT_TERMINAL_PROMPT"]="0";
        start.Environment["GIT_NO_LAZY_FETCH"]="1";
        foreach (var arg in new[]{"--no-optional-locks","-c","core.fsmonitor=false","-C",root}.Concat(arguments))
            start.ArgumentList.Add(arg);
        using var process=new Process{StartInfo=start};
        try
        {
            if (!process.Start()) return null;
            var output=process.StandardOutput.ReadToEndAsync();
            var errors=process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                process.Kill();
                return null;
            }
            if (!Task.WaitAll([output,errors],1000) || process.ExitCode!=0 || errors.Result.Length!=0) return null;
            return output.Result;
        }
        catch (Exception e) when (e is IOException or Win32Exception or InvalidOperationException or AggregateException)
        { return null; }
    }
}
