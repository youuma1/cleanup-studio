using System;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]


namespace CleanupStudio {
    internal enum DiagnosticState {Success, NoData, Error}
    internal sealed class DiagnosticReply {
        internal DiagnosticState State;
        internal string Output;
        internal string Text {get{return State==DiagnosticState.NoData?"Данных нет.":State==DiagnosticState.Error?"Ошибка диагностики: "+Output:Output;}}
    }
    internal static class Engine {
        internal class DefenderStatus {
            public bool? RealTimeProtection {get;set;}
            public string Definitions {get;set;}
            public string LastScan {get;set;}
        }
        internal sealed class HealthStatus : DefenderStatus {
            public DiagnosticState State {get;set;}
            public string Report {get;set;}
            public string LastUpdate {get;set;}
            public bool? RebootRequired {get;set;}
            public long ElapsedMs {get;set;}
        }
        public static string Size(long bytes) {
            decimal value=bytes;
            int index=0;
            while(Math.Abs(value)>=1000 && index<4){value/=1000;index++;}
            string unit=index switch {0=>L.T("B"),1=>L.T("KB"),2=>L.T("MB"),3=>L.T("GB"),_=>L.T("TB")};
            return value.ToString("#,0.##",CultureInfo.GetCultureInfo(L.Code))+" "+unit;
        }
    }
}
