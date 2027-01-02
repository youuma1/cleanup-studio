using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CleanupStudio {
    internal static partial class WinGet {
        static readonly Encoding Utf8NoBom=new UTF8Encoding(false,true);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern int MultiByteToWideChar(uint codePage,uint flags,byte[] bytes,int byteCount,char[] chars,int charCount);

        internal static string DecodeConsoleBytes(byte[] bytes,uint oemCodePage=866,uint ansiCodePage=1251) {
            if(bytes==null || bytes.Length==0)return "";
            try { return Utf8NoBom.GetString(bytes).TrimStart('\uFEFF'); }
            catch(DecoderFallbackException) { Debug.WriteLine("WinGet output is not UTF-8. Trying OEM and ANSI."); }
            foreach(uint cp in new[]{oemCodePage,ansiCodePage}) {
                int len=MultiByteToWideChar(cp,0x00000008,bytes,bytes.Length,null,0);
                if(len>0) {
                    var buf=new char[len];
                    if(MultiByteToWideChar(cp,0x00000008,bytes,bytes.Length,buf,len)==len)
                        return new string(buf);
                }
            }
            return Encoding.UTF8.GetString(bytes);
        }

        internal static WinGetOutput Capture(ProcessStartInfo info,TimeSpan timeout,CancellationToken cancel,bool mutating=false,Encoding encoding=null,Action<string> onLine=null) {
            cancel.ThrowIfCancellationRequested();
            info.UseShellExecute=false;
            info.CreateNoWindow=true;
            info.RedirectStandardOutput=true;
            info.RedirectStandardError=true;
            info.StandardOutputEncoding=encoding??Encoding.UTF8;
            info.StandardErrorEncoding=encoding??Encoding.UTF8;
            var process=new Process{StartInfo=info};
            bool detach=false;
            try {
                if(!process.Start())throw new InvalidOperationException("WinGet не запустился.");
                using var job=mutating?null:ChildProcessJob.Attach(process);
                var stdout=process.StandardOutput;
                var stderr=process.StandardError;
                var output=new CapturedStream();
                var errors=new CapturedStream();
                var drain=Task.WhenAll(output.Drain(stdout,onLine),errors.Drain(stderr,onLine));
                try {
                    var watch=Stopwatch.StartNew();
                    while(!process.WaitForExit(150)) {
                        cancel.ThrowIfCancellationRequested();
                        if(watch.Elapsed>=timeout)return new WinGetOutput{TimedOut=true};
                    }
                    if(!drain.Wait(2000))output.Incomplete();
                    bool truncated, errorTruncated;
                    string text=output.Snapshot(out truncated);
                    string detail=errors.Snapshot(out errorTruncated);
                    return new WinGetOutput{ExitCode=process.ExitCode,Output=text,Error=detail,Truncated=truncated || errorTruncated};
                } finally {
                    if(mutating && !process.HasExited) {
                        // Keep draining mutating child pipes until exit to prevent ERROR_BROKEN_PIPE.
                        detach=true;
                        _ = drain.ContinueWith(_=>{
                            try { process.WaitForExit(); }
                            catch(Exception ex) when(ex is InvalidOperationException or Win32Exception) { Trace.TraceInformation(ex.Message); }
                            finally { stdout.Dispose(); stderr.Dispose(); process.Dispose(); }
                        },TaskScheduler.Default);
                    } else {
                        if(!mutating && !process.HasExited) {
                            try {process.Kill(true);process.WaitForExit(3000);}
                            catch(InvalidOperationException error) {
                                Trace.TraceWarning(error.Message);
                            } catch(Win32Exception error) {
                                Trace.TraceInformation(error.Message);
                            }
                        }
                        stdout.Dispose();
                        stderr.Dispose();
                    }
                }
            } finally {
                if(!detach)process.Dispose();
            }
        }
        sealed class CapturedStream {
            const int Limit=524288;
            readonly StringBuilder text=new StringBuilder();
            bool truncated;
            internal void Incomplete() {lock(text)truncated=true;}
            internal string Snapshot(out bool partial) {
                lock(text) {
                    partial=truncated;
                    return text.ToString();
                }
            }
            internal async Task Drain(StreamReader stream,Action<string> onLine=null) {
                var chunk=new char[4096];
                var pending=onLine!=null?new StringBuilder(256):null;
                try {
                    int count;
                    while((count=await stream.ReadAsync(chunk,0,chunk.Length).ConfigureAwait(false))>0) {
                        lock(text) {
                            int room=Limit-text.Length;
                            if(count>room)truncated=true;
                            if(room>0)text.Append(chunk,0,Math.Min(room,count));
                        }
                        if(pending!=null) {
                            for(int i=0;i<count;i++) {
                                char c=chunk[i];
                                if(c is '\r' or '\n') {
                                    if(pending.Length>0) {
                                        string line=pending.ToString();
                                        pending.Clear();
                                        try { onLine(line); } catch(Exception ex) { Debug.WriteLine(ex.GetType().Name); }
                                    }
                                } else if(pending.Length<512) {
                                    pending.Append(c);
                                }
                            }
                        }
                    }
                    if(pending is {Length:>0}) {
                        try { onLine(pending.ToString()); } catch(Exception ex) { Debug.WriteLine(ex.GetType().Name); }
                        pending.Clear();
                    }
                } catch(IOException) {Incomplete();}
                catch(ObjectDisposedException) {Incomplete();}
            }
        }
    }
}
