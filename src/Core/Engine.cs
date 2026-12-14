using System;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;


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
            double abs=Math.Abs((double)bytes);
            var culture=CultureInfo.GetCultureInfo(L.Code);
            bool cyrillic=L.Code=="ru";
            string gib=cyrillic?"ГиБ":"GiB",mib=cyrillic?"МиБ":"MiB",kib=cyrillic?"КиБ":"KiB",b=cyrillic?"Б":"B";
            return abs >= 1073741824d ? (bytes / 1073741824d).ToString("N2",culture)+" "+gib :
                   abs >= 1048576d ? (bytes / 1048576d).ToString("N1",culture)+" "+mib :
                   abs >= 1024d ? (bytes / 1024d).ToString("N1",culture)+" "+kib : bytes.ToString("N0",culture)+" "+b;
        }
    }
}
