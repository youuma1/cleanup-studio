using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CleanupStudio {
    internal static partial class WinGet {
        static readonly char[] LineBreaks=['\n','\r'];
        static readonly System.Buffers.SearchValues<char> ColonChars=System.Buffers.SearchValues.Create(":\uFF1A");
        public static PackageScan Parse(string content,int code,bool truncated=false) => Parse(content,code,truncated,null);
        internal static PackageScan Parse(string content,int code,bool truncated,string defaultSource) {
            var scan = new PackageScan{ExitCode=code};
            if (code == NoUpdate) { scan.Status="WinGet не нашёл применимых обновлений."; return scan; }
            if (code != 0) { scan.Failed=true; scan.Status="Проверка WinGet не завершилась. Проверьте App Installer и доступность источников. Код 0x"+code.ToString("X8",CultureInfo.InvariantCulture); return scan; }
            var lines = Escape.Replace(content ?? "", "").Split(LineBreaks,StringSplitOptions.RemoveEmptyEntries);
            var ids = new Dictionary<string,Package>(StringComparer.OrdinalIgnoreCase);
            var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool invalidRows = truncated;
            bool allowFour = !string.IsNullOrEmpty(defaultSource) && Identifier(defaultSource);
            for (int i=0;i+1<lines.Length;i++) {
                if (!Regex.IsMatch(lines[i+1],@"^\s*-{8,}(?:\s+-+)*\s*$")) continue;
                var header = Regex.Matches(lines[i],@"\S+(?: \S+)*(?=\s{2,}|$)");
                bool alignedColumns = (allowFour && header.Count==4) || header.Count==5 || header.Count==6;
                if (!alignedColumns) header=Regex.Matches(lines[i],@"\S+");
                int[] columns=header.Cast<Match>().Select(m=>DisplayPosition(lines[i],m.Index)).ToArray();
                for (int j=i+2;j<lines.Length;j++) {
                    if (IsProgress(lines[j]))continue;
                    if (Regex.IsMatch(lines[j],@"^\s*-{8,}\s*$")) break;
                    var fields=(columns.Length==4 && allowFour) || columns.Length==5 || columns.Length==6 ? SplitColumns(lines[j],columns) : [];
                    if (!ValidRow(fields,allowFour)) {
                        if(fields.Length>=4 && Clipped(fields[1]) && fields[0].Length>0 && fields[2].Length>0 && Regex.IsMatch(fields[3],@"\d")) {
                            string src=fields.Length==4?defaultSource:fields[fields.Length-1];
                            if(Identifier(src)) {
                                string prefix=fields[1].Replace("...","",StringComparison.Ordinal).TrimEnd('…').Trim();
                                if(prefix.Length>=3)scan.Clipped.Add(new ClippedWinGetRow(fields[0],prefix,fields[2],fields[3],src,"Неизвестно"));
                            }
                            invalidRows=true;
                            continue;
                        }
                        if(fields.Length>1 && (Clipped(fields[1]) || Clipped(fields[fields.Length-1]))) {
                            invalidRows=true;
                            continue;
                        }
                        if(alignedColumns && fields.Length>=5 && fields[0].Length>0 && fields[1].Length>0 &&
                            !fields[1].AsSpan().ContainsAny(" \t") && fields[2].Length>0 &&
                            Regex.IsMatch(fields[3],@"\d") && Identifier(fields[fields.Length-1]) && !Identifier(fields[1])) {
                            invalidRows=true;
                            continue;
                        }
                        fields=allowFour ? FallbackColumns4(lines[j]) : FallbackColumns(lines[j]);
                    }
                    if (!ValidRow(fields,allowFour)) {
                        if (!IsSummary(lines[j]))invalidRows=true;
                        if(scan.Packages.Count>0 && j+1<lines.Length && Regex.IsMatch(lines[j+1],@"^\s*-{8,}\s*$")) break;
                        continue;
                    }
                    string source,scope;
                    if(fields.Length==4 && allowFour) {
                        source=defaultSource;
                        scope="Неизвестно";
                    } else {
                        bool sourceFirst=fields.Length==6 && (ScopeName(fields[5])!="Неизвестно" ||
                            (header.Count==6 && Regex.IsMatch(header[4].Value,@"^(source|источник)$",RegexOptions.IgnoreCase)));
                        scope=fields.Length==6?ScopeName(fields[sourceFirst?5:4]):"Неизвестно";
                        source=fields[sourceFirst?4:fields.Length-1];
                    }
                    if (!Identifier(source)) {invalidRows=true;continue;}
                    var key = fields[1] + "|" + source;
                    if(ambiguous.Contains(key))continue;
                    Package first;
                    if(ids.TryGetValue(key,out first)) {
                        if(first.Installed!=fields[2] || first.Available!=fields[3] || first.Scope!=scope) {
                            scan.Packages.Remove(first);
                            ambiguous.Add(key);
                            invalidRows=true;
                        }
                    } else {
                        var package=new Package{Name=SupportDiagnostics.DisplayLine(fields[0]).Trim(),Id=fields[1],Installed=fields[2],Available=fields[3],Source=source,Scope=scope};
                        ids.Add(key,package);
                        scan.Packages.Add(package);
                    }
                }
                break;
            }
            // Resolve conflicting duplicate IDs first, even when one row reports no change.
            scan.Packages.RemoveAll(x=>string.Equals(x.Installed.Trim(),x.Available.Trim(),StringComparison.OrdinalIgnoreCase));
            scan.Partial=invalidRows;
            scan.Status = (scan.Packages.Count == 0 ? "Список обновлений недоступен или пуст. Проверьте App Installer." :
                "Доступно обновлений: "+scan.Packages.Count+".")+(invalidRows?" Часть списка не прочитана.":"");
            return scan;
        }
        internal static int RecoverClippedIds(PackageScan scan,IEnumerable<string> fullIds) {
            if(scan==null || scan.Clipped.Count==0 || fullIds==null)return 0;
            var pool=fullIds.Where(Identifier).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(pool.Length==0)return 0;
            var existing=scan.Packages.Select(p=>p.Id+"|"+p.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int recovered=0;
            var remaining=new List<ClippedWinGetRow>();
            foreach(var row in scan.Clipped) {
                var matches=pool.Where(id=>id.StartsWith(row.PrefixId,StringComparison.OrdinalIgnoreCase)).ToArray();
                if(matches.Length==1) {
                    string fullId=matches[0];
                    if(existing.Add(fullId+"|"+row.Source) && !string.Equals(row.Installed.Trim(),row.Available.Trim(),StringComparison.OrdinalIgnoreCase)) {
                        scan.Packages.Add(new Package{Name=SupportDiagnostics.DisplayLine(row.Name).Trim(),Id=fullId,Installed=row.Installed,Available=row.Available,Source=row.Source,Scope=row.Scope});
                    }
                    recovered++;
                } else {
                    remaining.Add(row);
                }
            }
            scan.Clipped.Clear();
            scan.Clipped.AddRange(remaining);
            if(recovered>0 && remaining.Count==0)scan.Partial=false;
            return recovered;
        }
        static bool IsProgress(string line) {
            return Regex.IsMatch(line.Trim(),@"^(?:[|/\\-]|[█▒░▓].*|working[\s.…]*|выполняется[\s.…]*|загрузка[\s.…]*)$",RegexOptions.IgnoreCase);
        }
        static bool IsSummary(string line) {
            return Regex.IsMatch(line.Trim(),
                @"^(?:\d+\s+(?:upgrades? available|Aktualisierungen? verf\u00fcgbar|mises? \u00e0 niveau disponibles?|actualizaciones? disponibles?|atualiza\u00e7(?:\u00e3o|\u00f5es) dispon\u00edve(?:l|is)|aktualizac[\u00edei]\s+k\s+dispozici)\.?|" +
                @"(?:Доступны обновления|Aktualisierungen verf\u00fcgbar|Mises \u00e0 niveau disponibles|Actualizaciones disponibles):\s*\d+\.?|" +
                @"\d+\s*(?:個のアップグレード|个升级可用).*|" +
                @".*\bwinget\s+pin\b.*|.*--include-pinned.*|" +
                @"Несколько.*--include-unknown.*|.*--include-unknown.*)$",
                RegexOptions.IgnoreCase);
        }
        static bool ValidRow(string[] fields,bool allowFour=false) {
            if((fields.Length!=5 && fields.Length!=6 && !(allowFour && fields.Length==4)) || fields[0].Length==0 ||
                !Identifier(fields[1]) || fields[2].Length==0 || !Regex.IsMatch(fields[3],@"\d"))return false;
            if(fields.Length==4)return allowFour;
            if(fields.Length==5)return Identifier(fields[4]);
            return Identifier(fields[5]) || (ScopeName(fields[5])!="Неизвестно" && Identifier(fields[4]));
        }
        static string[] FallbackColumns(string line) {
            var m=Regex.Match(line,@"^\s*(.+?)\s+([A-Za-z0-9][A-Za-z0-9._-]*)\s+(\S+)\s+(\S*\d\S*)\s+(?:(user|machine|system)\s+)?([A-Za-z0-9][A-Za-z0-9._-]*)\s*$",RegexOptions.IgnoreCase);
            if(!m.Success)return [];
            return Enumerable.Range(1,6).Where(i=>i!=5 || m.Groups[5].Success).Select(i=>m.Groups[i].Value).ToArray();
        }
        static string[] FallbackColumns4(string line) {
            var m=Regex.Match(line,@"^\s*(.+?)\s+([A-Za-z0-9][A-Za-z0-9._-]*\.[A-Za-z0-9._-]+|[A-Za-z0-9]{10,16})\s+(\S+)\s+(\S*\d\S*)\s*$",RegexOptions.IgnoreCase);
            if(!m.Success)return [];
            return [m.Groups[1].Value,m.Groups[2].Value,m.Groups[3].Value,m.Groups[4].Value];
        }
        static string ScopeName(string value) {
            if (Regex.IsMatch(value,@"^(user|пользователь|benutzer|utilisateur|usuario|u\u017eivatel|usu\u00e1rio|ユーザー|用户)$",RegexOptions.IgnoreCase)) return "User";
            if (Regex.IsMatch(value,@"^(machine|system|система|системная|computer|ordinateur|m\u00e1quina|maquina|po\u010d\u00edta\u010d|コンピューター|计算机)$",RegexOptions.IgnoreCase)) return "System";
            return "Неизвестно";
        }
        static int DisplayPosition(string text,int end) {
            int position=0;
            for(int i=0;i<end;i++) position+=CellWidth(text[i]);
            return position;
        }
        static int CellWidth(char c) {
            var category=CharUnicodeInfo.GetUnicodeCategory(c);
            if (category==UnicodeCategory.NonSpacingMark || category==UnicodeCategory.EnclosingMark) return 0;
            return c>=0x1100 && c<=0x115f || c>=0x2e80 && c<=0xa4cf || c>=0xac00 && c<=0xd7a3 ||
                c>=0xf900 && c<=0xfaff || c>=0xff01 && c<=0xff60 ? 2 : 1;
        }
        static string[] SplitColumns(string value,int[] start) {
            var fields = new StringBuilder[start.Length];
            for (int i=0;i<fields.Length;i++) fields[i]=new StringBuilder();
            int column=0, position=0;
            for (int i=0;i<value.Length;i++) {
                var c=value[i];
                while (column<start.Length-1 && position>=start[column+1]) column++;
                fields[column].Append(c);
                if (Char.IsHighSurrogate(c) && i+1<value.Length && Char.IsLowSurrogate(value[i+1])) {
                    fields[column].Append(value[++i]); position+=2;
                } else {
                    position+=CellWidth(c);
                }
            }
            return fields.Select(x=>x.ToString().Trim()).ToArray();
        }

        static bool IsPinUnsupportedOutput(string output,string error) {
            string combined=((output??"")+"\n"+(error??"")).ToLowerInvariant();
            return combined.Contains("unrecognized command",StringComparison.Ordinal) ||
                combined.Contains("unknown command",StringComparison.Ordinal) ||
                combined.Contains("нераспознанная команда",StringComparison.Ordinal) ||
                combined.Contains("неизвестная команда",StringComparison.Ordinal);
        }

        internal static PinListResult ParsePinList(string content,int code,string error=null) {
            var result=new PinListResult();
            if(code==PinDoesNotExist) {
                result.Status="Закреплённых пакетов нет.";
                return result;
            }
            if(code!=0) {
                if(IsPinUnsupportedOutput(content,error)) {
                    result.Supported=false;
                    result.Status="Установленная версия WinGet не поддерживает закрепление (pin). Обновите App Installer.";
                    return result;
                }
                string cleanOut=Escape.Replace(content??"","").Trim();
                if(cleanOut.Contains("No pins",StringComparison.OrdinalIgnoreCase) ||
                    cleanOut.Contains("Нет закреп",StringComparison.OrdinalIgnoreCase) ||
                    cleanOut.Contains("не найдено",StringComparison.OrdinalIgnoreCase)) {
                    result.Status="Закреплённых пакетов нет.";
                    return result;
                }
                result.Incomplete=true;
                result.Status="Не удалось получить список закреплений WinGet (код 0x"+code.ToString("X8",CultureInfo.InvariantCulture)+")."+Diagnostic(error);
                return result;
            }
            var lines=Escape.Replace(content??"","").Split(LineBreaks,StringSplitOptions.RemoveEmptyEntries);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i+1<lines.Length;i++) {
                if(!Regex.IsMatch(lines[i+1],@"^\s*-{8,}(?:\s+-+)*\s*$"))continue;
                var header=Regex.Matches(lines[i],@"\S+(?: \S+)*(?=\s{2,}|$)");
                bool alignedColumns=header.Count>=4 && header.Count<=5;
                if(!alignedColumns)header=Regex.Matches(lines[i],@"\S+");
                int[] columns=header.Cast<Match>().Select(m=>DisplayPosition(lines[i],m.Index)).ToArray();
                for(int j=i+2;j<lines.Length;j++) {
                    if(IsProgress(lines[j]))continue;
                    if(Regex.IsMatch(lines[j],@"^\s*-{8,}\s*$"))break;
                    var fields=columns.Length>=4 && columns.Length<=5 ? SplitColumns(lines[j],columns) : [];
                    if(alignedColumns && fields.Length>=4 && fields[0].Length>0 && fields[1].Length>0 &&
                        !fields[1].AsSpan().ContainsAny(" \t") && fields[2].Length>0 &&
                        Identifier(fields[3]) && !Identifier(fields[1])) {
                        result.Incomplete=true;continue;
                    }
                    if(fields.Length<4 || !Identifier(fields[1])) {
                        var m=Regex.Match(lines[j],@"^\s*(.+?)\s+([A-Za-z0-9][A-Za-z0-9._-]*)\s+(\S+)\s+([A-Za-z0-9][A-Za-z0-9._-]*)(?:\s+(.+?))?\s*$");
                        if(m.Success) {
                            fields=new[]{m.Groups[1].Value.Trim(),m.Groups[2].Value.Trim(),m.Groups[3].Value.Trim(),m.Groups[4].Value.Trim(),m.Groups[5].Success?m.Groups[5].Value.Trim():""};
                        } else {
                            result.Incomplete=true;continue;
                        }
                    }
                    if(!Identifier(fields[1]) || !Identifier(fields[3])){result.Incomplete=true;continue;}
                    if(seen.Add(fields[1])) {
                        result.Pins.Add(new PinnedPackage {
                            Name=fields[0],
                            Id=fields[1],
                            Version=fields.Length>2?fields[2]:"",
                            Source=fields.Length>3?fields[3]:"",
                            PinType=fields.Length>4?fields[4]:""
                        });
                    }
                }
                break;
            }
            if(result.Pins.Count==0&&!Regex.IsMatch(content??"",
                @"(?i)No pins|Закрепления не настроены|Нет закреп|Keine Pins|No hay.*(?:pin|anclaj)|Aucune\s+\u00e9pingle|Aucun\s+pin|Nenhum\s+(?:pin|fixado)|N\u00e3o\s+h\u00e1\s+pins|Nejsou\s+nakonfigurov\u00e1ny|\u017d\u00e1dn\u00e9\s+(?:piny|p\u0159ipnut)|ピンは構成されていません|ピンがありません|未配置任何固定|没有固定"))
                result.Incomplete=true;
            result.Status=result.Incomplete?"Не удалось прочитать все закрепления.":result.Pins.Count==0?"Закреплённых пакетов нет.":"Закреплено пакетов: "+result.Pins.Count+".";
            return result;
        }

        internal static PackageDetails ParseShowOutput(string id,string content,int code,string error=null) {
            var details=new PackageDetails {Id=id};
            if(code!=0) {
                details.Error="Не удалось получить сведения о пакете (код 0x"+code.ToString("X8",CultureInfo.InvariantCulture)+")."+Diagnostic(error);
                return details;
            }
            string clean=Escape.Replace(content??"","").Trim();
            details.RawText=clean;
            details.Success=true;
            var lines=clean.Split(LineBreaks,StringSplitOptions.RemoveEmptyEntries);
            bool inNotes=false;
            var notesLines=new List<string>();
            foreach(string raw in lines) {
                if(inNotes) {
                    if(raw.Length>0 && (raw[0]==' ' || raw[0]=='\t') && notesLines.Count<15) {
                        string line=raw.Trim();
                        if(line.Length>0)notesLines.Add(line);
                        continue;
                    }
                    inNotes=false;
                }
                int colon=raw.AsSpan().IndexOfAny(ColonChars);
                if(colon<=0)continue;
                string key=raw.Substring(0,colon).Trim().ToLowerInvariant();
                string val=raw.Substring(colon+1).Trim();
                if(key=="release notes" || key=="заметки о выпуске" || key=="примечания к выпуску" || key=="versionshinweise" || key=="notas de la versión" || key=="notes de publication" || key=="リリース ノート" || key=="发行说明") {
                    inNotes=true;
                    if(val.Length>0)notesLines.Add(val);
                    continue;
                }
                if(String.IsNullOrEmpty(val))continue;
                if((key=="publisher" || key=="издатель" || key=="herausgeber" || key=="éditeur" || key=="editor" || key=="vydavatel" || key=="発行元" || key=="发布者") && String.IsNullOrEmpty(details.Publisher))details.Publisher=val;
                else if((key=="version" || key=="версия" || key=="versión" || key=="versão" || key=="verze" || key=="バージョン" || key=="版本") && String.IsNullOrEmpty(details.Version))details.Version=val;
                else if((key=="homepage" || key=="домашняя страница" || key=="publisher url" || key=="url издателя" || key=="startseite" || key=="page d'accueil" || key=="página principal" || key=="domovská stránka" || key=="ホームページ" || key=="主页") && String.IsNullOrEmpty(details.Homepage))details.Homepage=val;
                else if((key=="license" || key=="лицензия" || key=="lizenz" || key=="licence" || key=="licencia" || key=="licença" || key=="ライセンス" || key=="许可证") && String.IsNullOrEmpty(details.License))details.License=val;
                else if((key=="release notes url" || key=="url заметок о выпуске" || key=="url примечаний к выпуску") && String.IsNullOrEmpty(details.ReleaseNotesUrl))details.ReleaseNotesUrl=val;
                else if((key=="description" || key=="описание" || key=="beschreibung" || key=="descripción" || key=="descrição" || key=="popis" || key=="説明" || key=="说明") && String.IsNullOrEmpty(details.Description))details.Description=val;
            }
            if(notesLines.Count>0) {
                string joined=String.Join("\n",notesLines);
                details.ReleaseNotes=joined.Length>1500?joined[..1500]+"…":joined;
            }
            return details;
        }
    }
}
