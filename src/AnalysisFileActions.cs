using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LocalSweep;

internal enum AnalysisAction { Open, Reveal, Preview }
internal sealed record AnalysisReceipt(string Message,string? Text=null);

// The UI supplies rows from the active inventory, never a path typed by the caller.
internal sealed class AnalysisFileActions(Action<ProcessStartInfo> open,Action<string[]> reveal)
{
    internal const int Limit=20;
    private const int TextLimit=64*1024;
    internal static readonly AnalysisFileActions Windows=new(start=>Process.Start(start)?.Dispose(),RevealInExplorer);

    private static bool TextFormat(string ext)=>ext is ".txt" or ".log" or ".md" or ".csv" or ".tsv"
        or ".json" or ".xml" or ".yaml" or ".yml" or ".ini";
    private static bool Document(string ext)=>ext is ".txt" or ".log" or ".md" or ".pdf" or ".docx" or ".xlsx"
        or ".pptx" or ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp";

    private static readonly string[] SystemFolders=new[]{Environment.SpecialFolder.Windows,
        Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,
        Environment.SpecialFolder.CommonApplicationData,Environment.SpecialFolder.ApplicationData,
        Environment.SpecialFolder.LocalApplicationData}.Select(folder=>Environment.GetFolderPath(folder))
        .Where(path=>path.Length>0).ToArray();

    internal static string? BlockReason(AnalysisAction action,IndexedFile[] files,Exclusions exclusions)
    {
        if(files.Length==0) return "請先選取項目。";
        if(files.Length>Limit) return $"一次最多選取 {Limit} 個檔案。";
        if(action==AnalysisAction.Preview && files.Length!=1) return "請只選取一個文字檔。";
        foreach(var file in files)
        {
            string path=file.Path;
            if(path.Length<4 || !char.IsAsciiLetter(path[0]) || path[1]!=':' || path[2]!='\\' ||
                path.AsSpan(3).Contains(':') || path.Split('\\').Any(p=>p.EndsWith('.') || p.EndsWith(' ')) ||
                file.Identity.Index==0 || (file.Attributes & FileInventory.Skip)!=0 ||
                exclusions.Matches(path) || SystemFolders.Any(root=>Scanner.Within(path,root)) ||
                ProtectedPaths.Contains(path,new Rule(path[..3],"","")))
                return "含已排除、受保護或無法核對的檔案。";
            if(file.Attributes.HasFlag(FileAttributes.Directory))
            {
                if(exclusions.ContainsDescendant(path)) return "資料夾內含已排除的項目。";
                if(action is not (AnalysisAction.Open or AnalysisAction.Reveal) || !ScopeProof.CanReview(file,exclusions))
                    return "請只選取可核對的個人資料夾。";
                continue;
            }
            string ext=Path.GetExtension(path).ToLowerInvariant();
            bool allowed=action switch
            {
                AnalysisAction.Open=>Document(ext),
                AnalysisAction.Preview=>TextFormat(ext),
                AnalysisAction.Reveal=>Document(ext) || TextFormat(ext) || ext is ".bin" or ".zip" or ".7z"
                    or ".rar" or ".mp4" or ".mov" or ".mkv" or ".avi" or ".mp3" or ".wav" or ".flac",
                _=>false
            };
            if(!allowed) return action==AnalysisAction.Preview ? "只支援純文字格式。" :
                "含不支援的檔案格式，請改選一般文件或圖片。";
        }
        return null;
    }

    // Parsing Shell items and dispatching handlers may block. Use the same STA model as the recycle adapter.
    internal Task<AnalysisReceipt> RunAsync(AnalysisAction action,FileInventory inventory,IndexedFile[] selection,
        Exclusions exclusions,CancellationToken token)
    {
        var files=selection.ToArray();
        var completion=new TaskCompletionSource<AnalysisReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            try { completion.SetResult(Run(action,inventory,files,exclusions,token)); }
            catch(Exception ex) { completion.SetException(ex); }
        }) { IsBackground=true, Name="LocalSweep file actions" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private AnalysisReceipt Run(AnalysisAction action,FileInventory inventory,IndexedFile[] files,
        Exclusions exclusions,CancellationToken token)
    {
        var locked=new Dictionary<IndexedFile,FileStream>(ReferenceEqualityComparer.Instance);
        var directories=new Dictionary<IndexedFile,Microsoft.Win32.SafeHandles.SafeFileHandle>(ReferenceEqualityComparer.Instance);
        int sent=0;
        bool handingOff=false;
        string Count()=>$"已交給 Windows {sent:N0} / {files.Length:N0} 個。";
        try
        {
            token.ThrowIfCancellationRequested();
            if(BlockReason(action,files,exclusions) is string reason) return new(reason);
            var expected=new HashSet<IndexedFile>(files,ReferenceEqualityComparer.Instance);
            if(expected.Count!=files.Length) throw new IOException();
            expected.RemoveWhere(inventory.OwnsFolder);
            foreach(var row in inventory.Files)
            {
                token.ThrowIfCancellationRequested();
                expected.Remove(row);
                if(expected.Count==0) break;
            }
            if(expected.Count>0) throw new IOException();

            // Validate the whole selection before dispatching anything. Keep every handle open
            // without write/delete sharing until the corresponding handoff has returned.
            foreach(var file in files)
            {
                token.ThrowIfCancellationRequested();
                string parent=Path.GetDirectoryName(file.Path)!;
                if(!Scanner.Within(file.Path,inventory.Root) || Path.GetFullPath(file.Path)!=file.Path ||
                    Scanner.LocalDirectory(parent)!=parent) throw new IOException();
                if(file.Attributes.HasFlag(FileAttributes.Directory))
                    directories.Add(file,FileIdentity.LockDirectory(file));
                else locked.Add(file,FileIdentity.OpenIndexed(file));
            }

            if(action==AnalysisAction.Preview)
            {
                var file=files[0];
                var stream=locked[file];
                token.ThrowIfCancellationRequested();
                var bytes=new byte[Math.Min(file.Size,TextLimit)];
                stream.ReadExactly(bytes);
                FileIdentity.VerifyIndexed(stream,file);
                token.ThrowIfCancellationRequested();
                bool clipped=file.Size>TextLimit;
                string? text=Decode(bytes,clipped);
                if(text==null) return new("無法預覽，請選擇 UTF-8 或含位元組順序標記的 UTF-16 純文字檔。");
                return new(clipped ? "已截斷，僅顯示前 64 KiB 的完整文字。" :
                    text.Length==0 ? "這是空白文件。" : "已顯示全文。",text);
            }

            var groups=action==AnalysisAction.Open ? files.Select(file=>new[]{file}) :
                files.GroupBy(file=>Path.GetDirectoryName(file.Path),StringComparer.Ordinal).Select(group=>group.ToArray());
            foreach(var group in groups)
            {
                token.ThrowIfCancellationRequested();
                foreach(var file in group)
                    if(directories.TryGetValue(file,out var handle)) FileIdentity.VerifyDirectory(handle,file);
                    else FileIdentity.VerifyIndexed(locked[file],file);
                token.ThrowIfCancellationRequested();
                handingOff=true;
                if(action==AnalysisAction.Open)
                    open(new ProcessStartInfo(group[0].Path)
                        {UseShellExecute=true,Verb="open",WorkingDirectory=Environment.SystemDirectory});
                else reveal(group.Select(file=>file.Path).ToArray());
                sent+=group.Length;
                handingOff=false;
            }
            return new(Count());
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested)
        {
            return new("已取消。"+(sent>0 ? Count() : ""));
        }
        catch(Exception ex) when(FileInventory.ReadFailure(ex) || ex is System.Security.SecurityException
            or Win32Exception or InvalidOperationException or COMException)
        {
            string reason=handingOff ? action==AnalysisAction.Open ? "開啟失敗，請確認預設應用程式。" :
                "定位失敗，請確認檔案總管可用。" : "檔案已變更或無法讀取，請重新掃描。";
            return new(reason+(sent>0 ? Count() : ""));
        }
        finally
        {
            foreach(var stream in locked.Values) stream.Dispose();
            foreach(var handle in directories.Values) handle.Dispose();
        }
    }

    private static string? Decode(ReadOnlySpan<byte> bytes,bool clipped)
    {
        Encoding encoding=new UTF8Encoding(false,true);
        if(bytes.StartsWith(Encoding.UTF8.Preamble)) bytes=bytes[3..];
        else if(bytes.StartsWith(Encoding.Unicode.Preamble) || bytes.StartsWith(Encoding.BigEndianUnicode.Preamble))
        {
            encoding=new UnicodeEncoding(bytes.StartsWith(Encoding.BigEndianUnicode.Preamble),false,true);
            bytes=bytes[2..];
        }
        try
        {
            var chars=new char[encoding.GetMaxCharCount(bytes.Length)];
            // A final character can straddle the byte limit. Do not read beyond the limit to finish it.
            encoding.GetDecoder().Convert(bytes,chars,!clipped,out _,out int length,out _);
            for(int i=0;i<length;i++)
                if(char.IsControl(chars[i]) && chars[i] is not ('\t' or '\r' or '\n')) return null;
            return new string(chars,0,length);
        }
        catch(DecoderFallbackException) { return null; }
    }

    [DllImport("shell32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,PreserveSig=false)]
    private static extern void SHParseDisplayName(string path,nint context,out nint pidl,uint attributes,nint result);
    [DllImport("shell32.dll",ExactSpelling=true)]
    private static extern nint ILFindLastID(nint pidl);
    [DllImport("shell32.dll",ExactSpelling=true,PreserveSig=false)]
    private static extern void SHOpenFolderAndSelectItems(nint folder,uint count,[In] nint[] items,uint flags);

    // Folder-relative children keep commas, spaces and metacharacters out of any command line.
    private static void RevealInExplorer(string[] paths)
    {
        nint folder=0;
        var absolute=new nint[paths.Length];
        try
        {
            SHParseDisplayName(Path.GetDirectoryName(paths[0])!,0,out folder,0,0);
            for(int i=0;i<paths.Length;i++) SHParseDisplayName(paths[i],0,out absolute[i],0,0);
            var items=absolute.Select(ILFindLastID).ToArray();
            SHOpenFolderAndSelectItems(folder,(uint)items.Length,items,0);
        }
        finally
        {
            foreach(var id in absolute) Marshal.FreeCoTaskMem(id);
            Marshal.FreeCoTaskMem(folder);
        }
    }
}
