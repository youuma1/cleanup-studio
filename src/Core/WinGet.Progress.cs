using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace CleanupStudio {
    internal static partial class WinGet {
        internal sealed record UpdateLiveProgress(string Stage,int? Percent,string Detail);

        static readonly Regex PercentPattern=new(@"(?<![\d.,])([0-9]{1,3}(?:[.,][0-9]+)?)\s*[%％]",RegexOptions.CultureInvariant);
        static readonly Regex TransferPattern=new(@"([0-9]{1,12}(?:[.,][0-9]{1,6})?)\s*(B|KB|KiB|MB|MiB|GB|GiB|Б|КБ|МБ|ГБ|Ko|Mo|Go)\s*/\s*([0-9]{1,12}(?:[.,][0-9]{1,6})?)\s*(B|KB|KiB|MB|MiB|GB|GiB|Б|КБ|МБ|ГБ|Ko|Mo|Go)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        static readonly Regex UserPathMask=new(@"(?:[A-Za-z]:[\\/]|[\\/]{2}|https?://|file:|%USERPROFILE%|%TEMP%).*",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

        static double UnitScale(string unit)=>unit.ToLowerInvariant() switch {
            "kb" or "kib" or "кб" or "ko"=>1024d,
            "mb" or "mib" or "мб" or "mo"=>1024d*1024d,
            "gb" or "gib" or "гб" or "go"=>1024d*1024d*1024d,
            _=>1d
        };

        internal static UpdateLiveProgress ParseLiveProgressLine(string rawLine) {
            if(string.IsNullOrWhiteSpace(rawLine))return null;
            // The stream reader caps frames at 512 chars. Never parse an unbounded line.
            if(rawLine.Length>512)return null;
            string clean=Escape.Replace(rawLine,"");
            if(clean.Contains('\x1b'))return null;
            clean=Regex.Replace(clean,@"[\p{Cc}\p{Cf}]"," ").Replace('\t',' ').Trim();
            if(clean.Length==0)return null;
            // Strip leading/trailing box-drawing progress bar glyphs and spinner ticks
            string textOnly=Regex.Replace(clean,@"[⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏█▓▒░■□▏▎▍▌▋▊▉]+"," ").Trim();
            if(textOnly.Length==0 || textOnly is "-" or "\\" or "|" or "/")return null;
            textOnly=Regex.Replace(textOnly,@"\s{2,}"," ");

            int? percent=null;
            var pct=PercentPattern.Match(textOnly);
            if(pct.Success && double.TryParse(pct.Groups[1].Value.Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double p) && p<=100)
                percent=(int)p;

            var xfer=TransferPattern.Match(textOnly);
            if(percent==null && xfer.Success &&
               double.TryParse(xfer.Groups[1].Value.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double cur) &&
               double.TryParse(xfer.Groups[3].Value.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double tot) &&
               tot>0) {
                double ratio=(cur*UnitScale(xfer.Groups[2].Value))/(tot*UnitScale(xfer.Groups[4].Value));
                percent=(int)Math.Clamp(Math.Min(ratio<1?99:100,Math.Round(ratio*100.0)),0,100);
            }

            string low=textOnly.ToLowerInvariant();
            string stage=null;
            if(low.Contains("successfully installed")||low.Contains("успешно установлено")||low.Contains("erfolgreich installiert")||
               low.Contains("instalado correctamente")||low.Contains("installé avec succès")||low.Contains("インストールされました"))
                stage="finishing";
            else if(low.Contains("starting package install")||low.Contains("запуск установки")||low.Contains("installing")||
                    low.Contains("установка")||low.Contains("installier")||low.Contains("instalando")||low.Contains("installation")||
                    low.Contains("extracting")||low.Contains("распаковка")||low.Contains("unpacking")||low.Contains("upgrading"))
                stage="installing";
            else if(low.Contains("verified installer hash")||low.Contains("хэш установщика")||low.Contains("хеш установщика")||
                    low.Contains("verifying")||low.Contains("проверка хэша")||low.Contains("проверка хеша")||low.Contains("sha256")||low.Contains("checksum"))
                stage="verifying";
            else if(xfer.Success||low.Contains("正在下载")||low.Contains("baixando")||low.Contains("stahování")||low.Contains("downloading")||low.Contains("скачивание")||low.Contains("загрузка")||
                    low.Contains("herunterladen")||low.Contains("descargando")||low.Contains("téléchargement")||low.Contains("ダウンロード"))
                stage="downloading";
            else if(low.Contains("found ")||low.Contains("найдено")||low.Contains("searching")||low.Contains("поиск")||
                    low.Contains("resolving")||low.Contains("fetching")||low.Contains("checking"))
                stage="checking";

            string detail=UserPathMask.Replace(textOnly,"••••");
            if(detail.Length>110)detail=string.Concat(detail.AsSpan(0,110),"…");
            if(stage==null && percent==null && detail.Length<4)return null;
            return new UpdateLiveProgress(stage,percent,detail);
        }
    }
}
