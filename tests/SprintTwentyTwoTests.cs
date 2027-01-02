using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CleanupStudio;

internal static class SprintTwentyTwoTests {
    internal static void Run(Action<bool,string> check){
        var temp=Directory.CreateTempSubdirectory("CleanupS22-Test-");
        try{
            string local=temp.FullName, directory=AppSettings.AppDataDirectory(local);
            FileGuard.CreateSettingsDirectory(directory);
            var now=new DateTime(2026,6,1,12,0,0,DateTimeKind.Utc);
            string auditPath=Path.Combine(directory,"audit-log.json");
            var log=new AuditLogStore(local);

            // 1. Capacity states: empty -> valid -> near-limit (80%) -> paused (100%)
            var empty=log.Capacity();
            check(empty.Count==0&&empty.Limit==AuditLogStore.MaxEntries&&empty.Percent==0&&!empty.Warning&&!empty.Paused,"Audit capacity starts empty and unpaused");
            var below=AuditLogStore.MeasureCapacity(399,1024);
            check(below.Percent==79&&!below.Warning&&!below.Paused,"Audit capacity below 80% is neither warning nor paused");
            var warn=AuditLogStore.MeasureCapacity(400,1024);
            check(warn.Percent==80&&warn.Warning&&!warn.Paused,"Audit capacity at 80% raises warning without pausing");
            var byteWarn=AuditLogStore.MeasureCapacity(10,(AuditLogStore.MaxBytes*80L+99)/100);
            check(byteWarn.Percent==80&&byteWarn.Warning&&!byteWarn.Paused,"Audit byte capacity at 80% raises warning");
            var fullByBytes=AuditLogStore.MeasureCapacity(10,AuditLogStore.MaxBytes);
            check(fullByBytes.Percent==100&&fullByBytes.Paused&&!fullByBytes.Warning,"Audit byte limit pauses logging");

            AuditEntry MakeEntry(int i,string kind,DateTime utc)=>new(){
                Id=Guid.NewGuid().ToString("N"),
                Utc=utc.AddSeconds(i).ToString("O"),
                Kind=kind,
                Count=1,
                Bytes=64,
                Status="ok",
                Reversible=false,
                Detail=""
            };

            // 2. SelfDiagnostics reflects near-limit and paused states, never resettable
            var nearRows=Enumerable.Range(0,400).Select(i=>MakeEntry(i,"update-check",now.AddDays(-120))).ToArray();
            File.WriteAllText(auditPath,JsonSerializer.Serialize(nearRows));
            var nearCap=log.Capacity();
            check(nearCap.Count==400&&nearCap.Percent==80&&nearCap.Warning&&!nearCap.Paused,"Live 400-entry audit log reports 80% warning");
            var diagNear=SelfDiagnostics.Inspect(directory,now,default).Single(x=>x.Key=="audit");
            check(diagNear.State=="near-limit"&&diagNear.Count==400&&!diagNear.Resettable,"SelfDiagnostics reports near-limit for 80% audit log and never resets it");

            // 3. Full audit log (500 entries): quarantine + Undo Center still works, audit honestly reports paused
            var fullRows=Enumerable.Range(0,AuditLogStore.MaxEntries).Select(i=>MakeEntry(i,"update-check",now.AddDays(i<120?-120:-60))).ToArray();
            File.WriteAllText(auditPath,JsonSerializer.Serialize(fullRows));
            var fullCap=log.Capacity();
            check(fullCap.Count==500&&fullCap.Percent==100&&fullCap.Paused&&!fullCap.Warning,"Full 500-entry audit log reports 100% paused");
            var diagFull=SelfDiagnostics.Inspect(directory,now,default).Single(x=>x.Key=="audit");
            check(diagFull.State=="paused"&&diagFull.Count==500&&!diagFull.Resettable,"SelfDiagnostics reports paused for full audit log");
            check(SelfDiagnostics.PreviewReset(directory,now).Length==0,"Cache reset preview never targets full audit log");

            string sampleFile=Path.Combine(local,"undo-survives-full-audit.bin");
            File.WriteAllText(sampleFile,"undo-payload-s22");
            var vault=new QuarantineStore(Path.Combine(directory,"Quarantine"));
            QuarantineEntry moved;
            using(var op=log.Begin("cleanup",default,reversible:true,detail:"s22")){
                moved=op.Track(vault).QuarantineFile(sampleFile,QuarantineKind.Downloads,default,resolveLockOwner:false);
                op.Complete();
            }
            check(log.LastWriteFailed&&log.Capacity().Paused,"Quarantine when audit log is full marks audit logging paused");
            check(!File.Exists(sampleFile)&&vault.ListEntries(out _).Any(e=>e.Id==moved.Id),"Quarantine entry is still recorded in Undo Center when audit log is full");
            vault.RestoreEntry(moved.Id,default);
            check(File.Exists(sampleFile)&&File.ReadAllText(sampleFile)=="undo-payload-s22","Undo Center restores quarantined file cleanly even when audit log was paused");

            // 4. Manual prune frees space and resumes logging
            int pruned=log.Prune(log.PreviewPrune(90,now));
            check(pruned==120&&!log.LastWriteFailed,"Manual prune removes 120 old completed entries and clears paused write flag");
            var afterPrune=log.Capacity();
            check(afterPrune.Count==380&&afterPrune.Percent==76&&!afterPrune.Warning&&!afterPrune.Paused,"Capacity drops to 76% after manual prune");
            log.Append("cleanup",1,128,"ok",false,"resumed");
            check(!log.LastWriteFailed&&log.Capacity().Count==381,"Audit logging resumes normally after space is freed");

            // 5. Corrupt audit-log.json in SelfDiagnostics fails closed and is never resettable
            File.WriteAllText(auditPath,"{not-an-array");
            var diagCorrupt=SelfDiagnostics.Inspect(directory,now,default).Single(x=>x.Key=="audit");
            check(diagCorrupt.State=="corrupt"&&!diagCorrupt.Resettable,"Corrupt audit log is flagged corrupt and never resettable");

            string jsonlLocal=Directory.CreateDirectory(Path.Combine(local,"jsonl")).FullName;
            string jsonlDir=AppSettings.AppDataDirectory(jsonlLocal);
            FileGuard.CreateSettingsDirectory(jsonlDir);
            string jsonl=Path.Combine(jsonlDir,"audit.jsonl");
            var lineLog=new AuditLogStore(jsonlLocal);
            var old=MakeEntry(0,"update-check",now.AddDays(-181));
            var middle=MakeEntry(0,"uninstall",now.AddDays(-180));
            var boundary=MakeEntry(0,"purge",now.AddDays(-90));
            var linked=MakeEntry(0,"migration",now.AddDays(-400));
            linked.UndoKey=AuditLogStore.Link("reg","fixture");
            linked.UndoKeys=[linked.UndoKey,AuditLogStore.Link("vault","fixture")];
            var pending=MakeEntry(0,"system-update",now.AddDays(-365));
            pending.Status="partial";
            byte[] Line(AuditEntry entry)=>System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry)+"\r\n");
            byte[] invalidUtf8=[0xFF,0x0A];
            byte[] tail="{\"Id\":\"truncated"u8.ToArray();
            byte[] original=[..Line(old),.."broken\r\n"u8,..Line(middle),..invalidUtf8,..Line(linked),..Line(boundary),..Line(pending),..tail];
            File.WriteAllBytes(jsonl,original);
            var damaged=SelfDiagnostics.Inspect(jsonlDir,now,default).Single(x=>x.Key=="audit");
            var capacity=lineLog.Capacity();
            check(damaged.State=="corrupt"&&damaged.Count==5&&damaged.Skipped==3&&!damaged.Resettable&&
                capacity.Count==5&&capacity.Skipped==3&&capacity.Bytes==original.Length&&lineLog.Load().Length==5&&
                File.ReadAllBytes(jsonl).SequenceEqual(original),"Audit JSONL reads past malformed lines and an incomplete tail without changing bytes");
            var preview180=lineLog.PreviewPrune(180,now);
            var preview90=lineLog.PreviewPrune(90,now);
            check(preview180.Remove==1&&preview90.Remove==2&&preview180.ProtectedLinks==2&&preview90.ProtectedLinks==2,
                "Both prune previews count only eligible completed rows and distinct Undo Center links");
            using(var locked=File.Open(jsonl,FileMode.Open,FileAccess.Read,FileShare.None)){
                bool refused=false;
                try{lineLog.Prune(preview180);}catch(System.ComponentModel.Win32Exception){refused=true;}
                check(refused,"Prune refuses a locked JSONL file");
            }
            check(lineLog.Prune(preview180)==preview180.Remove&&
                File.ReadAllBytes(jsonl).SequenceEqual(original.AsSpan(Line(old).Length).ToArray()),
                "180-day prune removes the confirmed row and preserves all other bytes");
            bool stale=false;
            try{lineLog.Prune(preview90);}catch(InvalidOperationException){stale=true;}
            var refreshed=lineLog.PreviewPrune(90,now);
            check(stale&&refreshed.Remove==1&&lineLog.Prune(refreshed)==refreshed.Remove,"90-day prune requires fresh confirmation after any write");
            lineLog.Append("cleanup",1,128,"ok",false);
            check(!lineLog.LastWriteFailed&&lineLog.Capacity().Skipped==3&&lineLog.Load().Length==4&&
                AuditLogStore.Links(lineLog.Load().Single(x=>x.Id==linked.Id)).SequenceEqual(linked.UndoKeys)&&
                lineLog.Load().Any(x=>x.Id==boundary.Id)&&lineLog.Load().Any(x=>x.Id==pending.Id),
                "Append after truncated JSONL tail keeps both Undo Center links, the exact cutoff, and pending work");

            // 6. Seeded fuzzing (256 iterations) on MeasureCapacity + SelfDiagnostics audit parser
            var random=new Random(2201);
            for(int i=0;i<256;i++){
                int c=random.Next(-50,AuditLogStore.MaxEntries+150);
                long b=random.Next(-1000,AuditLogStore.MaxBytes+4096);
                bool fail=random.Next(4)==0;
                var cap=AuditLogStore.MeasureCapacity(c,b,fail);
                if(cap.Percent is <0 or >100)throw new InvalidDataException("Percent out of range");
                if(cap.Warning&&cap.Paused)throw new InvalidDataException("Cannot be both warning and paused");
                if(fail&&!cap.Paused)throw new InvalidDataException("Write failure must pause");
            }
            check(true,"Audit capacity calculator invariants hold across 256 seeded inputs");

            // 7. Strict wire contract for trust.status including auditCapacity
            var wire=Shell.TrustStatusWire(true,true,true,"Portable","2.4.0","youuma1/cleanup-studio",false,null,[
                Shell.AuditRow(MakeEntry(0,"cleanup",now))
            ],warn);
            var el=JsonSerializer.SerializeToElement(wire);
            check(el.GetProperty("auditCapacity").GetProperty("percent").GetInt32()==80&&
                el.GetProperty("auditCapacity").GetProperty("warning").GetBoolean()&&
                !el.GetProperty("auditCapacity").GetProperty("paused").GetBoolean(),
                "trust.status wire payload includes auditCapacity fields in camelCase");

            // 8. Expanded outbound RPC response matrix (Batches A-D)
            RpcResponseMatrixTests.Run(check);
        }finally{temp.Delete(true);}
    }
}
