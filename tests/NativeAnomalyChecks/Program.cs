using HalconDotNet;
using MyVision.Models.Guangxun;
using MyVision.Models.Structures;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

static class Program
{
    const int Width = 320, Height = 220;
    static void Check(bool value,string reason) { if (!value) throw new Exception(reason); }

    static HObject Frame(byte[] texture, int seed, bool defect, int contrast=85)
    {
        var rng = new Random(seed);
        var pixels = texture.Select(v => (byte)(v + rng.Next(-2,3))).ToArray();
        if (defect)
            for (int y=85;y<144;y++)
                for (int x=114;x<191;x++) pixels[y*Width+x]=(byte)(128+((x/4+y/4)%2==0?contrast:-contrast));
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try { HOperatorSet.GenImage1(out var image,"byte",Width,Height,pin.AddrOfPinnedObject()); return image; }
        finally {pin.Free();}
    }

    static void Main()
    {
        var tmp = Directory.CreateTempSubdirectory("gx-native-anomaly-checks-");
        try
        {
            string P(string name)=>Path.Combine(tmp.FullName,name);
            var random = new Random(17);
            var texture = Enumerable.Range(0,Width*Height).Select(i=>(byte)random.Next(16,208)).ToArray();
            using var reference=Frame(texture,1,false);
            HOperatorSet.WriteImage(reference,"png",0,P("reference.png"));
            File.WriteAllText(P("roi.json"),"""{"shapes":[{"label":"detect","shape_type":"rectangle","points":[[25,22],[292,196]]}]}""");
            Directory.CreateDirectory(P("ok")); Directory.CreateDirectory(P("ng"));
            for (int i=0;i<5;i++)
            {
                using var image=Frame(texture,i+3,i==4);
                HOperatorSet.WriteImage(image,"png",0,P((i==4?"ng/":"ok/")+i+".png"));
            }
            using var positive=Frame(texture,98,true,122);
            File.WriteAllText(P("config.json"),"""
                {"padim":{"target_size":[96,96],"n_features":16},
                 "geliqi":{"patchcore":{"target_size":[96,96],"max_bank_size":100,"num_neighbors":3,"coreset_sampling_ratio":0.1}}}
                """);
            foreach(var (mode,profile) in new[]{(7,"tia"),(8,"geliqi")})
            {
                var watch=Stopwatch.StartNew();
                using var settings=new GuangxunToolInfo {Profile=profile};
                settings.PackagePath=settings.Build(mode,new GuangxunBuildRequest{OutputPath=P(profile),OkDirectory=P("ok"),NgDirectory=P("ng"),
                    ReferencePath=P("reference.png"),AnnotationPath=P("roi.json"),ConfigPath=P("config.json")});
                var training=watch.ElapsedMilliseconds;
                settings.LoadModel(mode);
                watch.Restart();
                var normal=settings.Inspect(mode,reference);
                var bad=settings.Inspect(mode,positive);
                long inspect=watch.ElapsedMilliseconds;
                Check(normal.IsOk && !bad.IsOk && bad.Score>normal.Score && bad.MarkCount>0,$"{profile} expected separation: {normal.Message} / {bad.Message}");
                Check(bad.Marks.SelectMany(m=>m.Points).All(p=>p.X>=0 && p.X<Width && p.Y>=0 && p.Y<Height),"overlay outside original image");
                settings.ReleaseModels();
                var reloaded=settings.Inspect(mode,positive);
                Check(reloaded.IsOk==bad.IsOk && Math.Abs(reloaded.Score.Value-bad.Score.Value)<.002*bad.Score && reloaded.Threshold==bad.Threshold,
                    $"reload changed output: {bad.Score:R} -> {reloaded.Score:R}");
                Console.WriteLine($"{profile}: OK={normal.Score:G8} NG={bad.Score:G8} threshold={bad.Threshold:G8} marks={bad.MarkCount} build={training}ms two inspections={inspect}ms");
            }
            foreach (var (mode,profile) in new[]{(7,"tia"),(8,"geliqi")})
            {
                string legacy=P("legacy-"+profile); Directory.CreateDirectory(legacy);
                FieldFixture.Write(legacy,mode,P("reference.png"),P("roi.json"));
                using var settings=new GuangxunToolInfo {Profile=profile,PackagePath=legacy};
                var result=settings.Inspect(mode,reference);
                double expected=mode==7 ? Math.Sqrt(14.25)/8 : Math.Sqrt(5);
                Check(!result.IsOk && result.MarkCount>0 && Math.Abs(result.Score.Value-expected)<1e-5,
                    $"legacy {profile}: {result.Message}; expected {expected}");
                settings.Threshold=result.Score;
                Check(!settings.Inspect(mode,reference).IsOk,"exact threshold must be NG");
                settings.Profile=mode==7 ? "guiguang_padim" : "toujing";
                try {settings.LoadModel(mode); throw new Exception("wrong field profile accepted");}
                catch(InvalidDataException) { }
                Console.WriteLine($"field state_dict {profile}: measured={result.Score:G9} expected={expected:G9}, wrong profile rejected");
            }
        }
        finally {tmp.Delete(true);}
    }
}
