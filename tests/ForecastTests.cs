using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using CleanupStudio;

internal static class ForecastTests {
    static void Require(bool ok,string message){
        if(!ok)throw new InvalidOperationException("Forecast: "+message);
    }

    internal static void Run(string root){
        string local=Path.Combine(root,"forecast");
        string volume=Path.Combine(local,"volume");
        string archive=Path.Combine(volume,"Archive");
        string growing=Path.Combine(volume,"Projects");
        string snapshots=Path.Combine(AppSettings.AppDataDirectory(local),"disk-snapshots");
        foreach(var path in new[]{local,volume,archive,growing})FileGuard.CreateSettingsDirectory(path);
        static void Add(string folder,string name,int bytes){
            using var handle=FileGuard.CreateExclusiveNewFile(Path.Combine(folder,name));
            using var stream=new FileStream(handle,FileAccess.Write);
            stream.Write(new byte[bytes]);
        }
        DiskScanResult Scan(string path)=>DiskAnalyzer.Analyze(path,default,null,null,snapshots,1,16,16,8);
        string Driver(bool privacy=false)=>StorageForecast.FindTopDriver(local,volume,privacy);

        Add(archive,"big.bin",8192);
        Add(growing,"first.bin",128);
        Require(Scan(volume).Root.TotalBytes==8320,"fixture must scan both files");
        Require(Driver()==null,"one snapshot gives no growth evidence");
        Add(growing,"second.bin",256);
        string newFolder=Path.Combine(volume,"Unseen");
        FileGuard.CreateSettingsDirectory(newFolder);
        Add(newFolder,"unknown.bin",4096);
        Require(Scan(volume).HasPreviousSnapshot,"second scan must load the first snapshot");
        Require(Driver()=="Projects","largest positive measured growth wins over size and missing baselines");
        Require(Driver(true)==null,"privacy hides the growth driver");
        string nested=Path.Combine(newFolder,"Nested");
        FileGuard.CreateSettingsDirectory(nested);
        Add(nested,"baseline.bin",32);
        Scan(newFolder);
        Add(nested,"noise.bin",512);
        Scan(newFolder);
        Require(Driver()=="Projects","nested scan must not replace a volume comparison");
        Scan(volume);
        Require(Driver()=="Unseen","subfolder growth counts once included in a volume scan");
        Scan(volume);
        Require(Driver()==null,"unchanged folders are not growth drivers");

        // A newer snapshot with no growth must supersede an older snapshot that had growth.
        string staleSnap=Path.Combine(snapshots,"snap-00000000000000000000000000000001.json");
        string freshSnap=Path.Combine(snapshots,"snap-ffffffffffffffffffffffffffffffff.json");
        void WriteSnap(string path,string utc,long bytes,long prevBytes){
            string json=JsonSerializer.Serialize(new{
                RootPath=volume,
                CapturedAtUtc=utc,
                Folders=new[]{new{Path=growing,Bytes=bytes,PreviousBytes=prevBytes}}
            });
            using var handle=FileGuard.CreateExclusiveNewFile(path);
            using var writer=new StreamWriter(new FileStream(handle,FileAccess.Write));
            writer.Write(json);
        }
        WriteSnap(staleSnap,"2099-01-01T00:00:00.0000000Z",1024,512);
        Require(Driver()=="Projects","older synthetic snapshot with growth becomes active driver");
        WriteSnap(freshSnap,"2099-01-02T00:00:00.0000000Z",1024,1024);
        Require(Driver()==null,"newer snapshot without growth must clear stale growth driver");
        FileGuard.RemoveFileSafe(staleSnap);
        FileGuard.RemoveFileSafe(freshSnap);

        const long GiB=1L<<30;
        var today=new DateTime(2026,12,14);
        StorageForecastResult Forecast(int count,long free)=>StorageForecast.Compute(volume,free,200*GiB,
            Enumerable.Range(0,count).Select(i=>new SpaceSample{Date=today.AddDays(-i),Free=free+i*GiB}),
            todayOverride:today);
        Require(Forecast(0,0).Status=="full","zero free bytes is full even without history");
        var full=Forecast(10,0);
        Require(full.Status=="full"&&full.DaysUntilFull is null or 0,"full disk cannot have one day left");
        foreach(int count in new[]{0,1,2,3,4}){
            var sparse=Forecast(count,20*GiB);
            Require(sparse.Status=="insufficient","fewer than four days of declining samples cannot emit a declining warning ("+count+")");
        }
        Require(Forecast(5,20*GiB).Status=="declining","five samples spanning four days emit a declining forecast");
        var timeline=StorageForecast.Compute(volume,20*GiB,200*GiB,[
            new(){Date=today.AddHours(1),Free=20*GiB},new(){Date=today,Free=21*GiB},
            new(){Date=today.AddDays(-30),Free=25*GiB},new(){Date=today.AddDays(-29),Free=24*GiB},
            new(){Date=today.AddDays(-5),Free=201*GiB},new(){Date=today.AddDays(1),Free=23*GiB}
        ],todayOverride:today);
        Require(timeline.History.Select(s=>s.Free).SequenceEqual(new[]{24*GiB,20*GiB}) &&
            timeline.SampleCount==timeline.History.Length,"chart and fit share validated daily observations");
        // Single-day temporary download spike on an otherwise stable disk must not trigger a false declining alarm
        var spikeSamples=new[]{
            new SpaceSample{Date=today.AddDays(-5),Free=200*GiB},
            new SpaceSample{Date=today.AddDays(-4),Free=200*GiB},
            new SpaceSample{Date=today.AddDays(-3),Free=200*GiB},
            new SpaceSample{Date=today.AddDays(-2),Free=200*GiB},
            new SpaceSample{Date=today.AddDays(-1),Free=200*GiB},
            new SpaceSample{Date=today,Free=180*GiB}
        };
        var spikeForecast=StorageForecast.Compute(volume,180*GiB,500*GiB,spikeSamples,todayOverride:today);
        Require(spikeForecast.Status=="stable","Theil-Sen forecast resists a single-day temporary spike");

        string Confidence(int count)=>JsonSerializer.SerializeToElement(Forecast(count,20*GiB))
            .GetProperty("Confidence").GetString();
        Require(Confidence(3)=="low","three samples cannot provide high confidence");
        Require(Confidence(30)=="high","a month of perfectly linear observations should be high confidence");
        Require(Enumerable.Range(4,26).Any(i=>Confidence(i)=="medium"),"confidence must include a medium tier");
        Console.WriteLine("PASS ForecastTests");
    }
}
