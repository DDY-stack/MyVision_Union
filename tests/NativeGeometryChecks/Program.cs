using HalconDotNet;
using MyVision.Models.Guangxun;
using MyVision.Models.Structures;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;

static class Program
{
    const int Width=320, Height=220;
    static void Check(bool value,string name) { if(!value) throw new Exception(name); Console.WriteLine(name); }
    static HObject Image(byte[] data)
    {
        var handle=GCHandle.Alloc(data,GCHandleType.Pinned);
        try { HOperatorSet.GenImage1(out var image,"byte",Width,Height,handle.AddrOfPinnedObject()); return image; }
        finally { handle.Free(); }
    }
    static byte[] Texture()
    {
        var a=new byte[Width*Height]; new Random(17).NextBytes(a); return a;
    }
    static void Fill(byte[] a,int x,int y,int w,int h,byte value)
    {
        for(int row=y;row<y+h;row++) Array.Fill(a,value,row*Width+x,w);
    }
    static int Main()
    {
        var root=Directory.CreateTempSubdirectory("gx-geometry-check-");
        try
        {
            string P(string n)=>Path.Combine(root.FullName,n);
            var bytes=Texture(); using var reference=Image(bytes);
            HOperatorSet.WriteImage(reference,"png",0,P("ref.png"));
            using var shift=GxRegistration.Translation(6,9);
            using var moved=GxRegistration.Warp(reference,shift,Width,Height);
            using var reg=GxRegistration.Match(reference,moved,12,true);
            Point point=GxRegistration.Map(reg,new Point(79,88));
            Check((point-new Point(70,82)).Length<.6,"translation with distributed inliers");
            double angle=.35,cos=Math.Cos(angle),sin=Math.Sin(angle);
            using var rotation=new HTuple(new[]{cos,sin,Height*.5*(1-cos)-Width*.5*sin,-sin,cos,Width*.5*(1-cos)+Height*.5*sin,0,0,1});
            using var rotated=GxRegistration.Warp(reference,rotation,Width,Height);
            using var rotateBack=GxRegistration.Match(reference,rotated);
            var original=new Point(100,70);
            Check((GxRegistration.Map(rotateBack,GxRegistration.Map(rotation,original))-original).Length<1.5,"projective registration tolerates 20 degree product rotation");
            File.WriteAllText(P("roi.json"),"""{"shapes":[{"label":"detect","shape_type":"rectangle","points":[[20,20],[295,200]]},{"label":"shield","shape_type":"rectangle","points":[[40,40],[60,60]]}]}""");
            Directory.CreateDirectory(P("ok"));
            HOperatorSet.WriteImage(reference,"png",0,P("ok/ref.png"));
            HOperatorSet.WriteImage(moved,"png",0,P("ok/moved.png"));
            var req=new GuangxunBuildRequest{OutputPath=P("diff"), ReferencePath=P("ref.png"),AnnotationPath=P("roi.json"),OkDirectory=P("ok"),InsetLeft=3,InsetTop=4};
            using var info=new GuangxunToolInfo {Pct=95,MinArea=40,OpenK=2};
            info.PackagePath=info.Build(9,req);
            info.LoadModel(9);
            var normal=info.Inspect(9,reference);
            Check(normal.IsOk,"median template accepts reference");
            var defect=(byte[])bytes.Clone(); Fill(defect,106,100,19,17,255); Fill(defect,43,43,14,13,255);
            using var changed=Image(defect); var result=info.Inspect(9,changed);
            Check(!result.IsOk && result.MarkCount==1 && result.Marks[0].Points.Any(p=>(p-new Point(106,100)).Length<5),"NG back-projected, shield excluded");
            Directory.CreateDirectory(P("colorok"));
            var colorBytes=(byte[])bytes.Clone(); Fill(colorBytes,90,84,18,16,90);
            using var red=Image(colorBytes);
            using var green=Image(colorBytes.Select(b=>(byte)(b/2)).ToArray());
            using var blue=Image(colorBytes.Select(b=>(byte)(b/3)).ToArray());
            HOperatorSet.Compose3(red,green,blue,out var color); using var ownColor=color;
            HOperatorSet.WriteImage(color,"png",0,P("colorok/a.png"));
            HOperatorSet.ScaleImage(color,out var brighter,1,20); using var ownBrighter=brighter;
            HOperatorSet.WriteImage(brighter,"png",0,P("colorok/b.png"));
            var colorPath=info.Build(9,req with {ReferencePath=P("colorok/a.png"),AnnotationPath="",InsetTop=0,InsetLeft=0,
                OkDirectory=P("colorok"),OutputPath=P("color-template")});
            HOperatorSet.ReadImage(out var median,Path.Combine(colorPath,"template.png")); using var ownMedian=median;
            for (int ch=1;ch<=3;ch++)
            {
                HOperatorSet.AccessChannel(median,out var plane,ch); using var ownPlane=plane;
                HOperatorSet.GetGrayval(plane,90,95,out var val); using var ownVal=val;
                int level=colorBytes[90*Width+95]/ch;
                Check(Math.Abs(val.D-(level+Math.Min(255,level+20))*.5)<=1.5,"color median channel "+ch);
            }
            File.WriteAllText(P("invalid.json"),"""{"shapes":[{"label":"detect","shape_type":"rectangle","points":[[20,20],[295,200]]},{"label":"shield","shape_type":"rectangle","points":[[15,15],[300,205]]}]}""");
            bool rejected=false;
            try { info.Build(9,req with {AnnotationPath=P("invalid.json"),OutputPath=P("invalid")}); }
            catch (InvalidDataException) { rejected=true; }
            Check(rejected&&!Directory.Exists(P("invalid"))&&!Directory.EnumerateDirectories(root.FullName,".gx-build-*").Any(),"empty effective ROI rejected without partial package");
            Directory.CreateDirectory(P("board"));
            GxPartGeometry.Teach("tia",req with{OutputPath=P("board")});
            using var board=new GxPartGeometry("tia",P("board")); var part=board.Split(moved,info).Single();
            using(part) Check((part.Outline[0]-new Point(32,30)).Length<2,"TIA taught ROI and inset mapped to original");
            Directory.CreateDirectory(P("pd"));
            int[][] boxes=[[55,90,75,110],[105,90,125,110],[155,90,175,110],[205,90,225,110]];
            File.WriteAllText(P("pd.json"),JsonSerializer.Serialize(new{register=new{boxes,jianjie_bbox=new[]{27,27,108,63},roi_size=36}}));
            GxPartGeometry.Teach("pd",req with{OutputPath=P("pd"),ConfigPath=P("pd.json")});
            using var pd=new GxPartGeometry("pd",P("pd")); var pdParts=pd.Split(moved,info);
            try {Check(pdParts.Count==4 && (pdParts[0].Outline[0]-new Point(56,88)).Length<2,"PD translation and four full crops");}
            finally {foreach(var p in pdParts)p.Dispose();}
            var chips=Texture();
            for(int y=0;y<Height;y++) for(int x=0;x<Width;x++)
            {
                bool on=x>=30&&x<290&&(y>=25&&y<74||y>=135&&y<184);
                chips[y*Width+x]=(byte)((on?160:0)+chips[y*Width+x]%65);
            }
            using var chipRef=Image(chips);
            HOperatorSet.WriteImage(chipRef,"png",0,P("chips.png"));
            Directory.CreateDirectory(P("coc"));
            File.WriteAllText(P("coc.json"),"""{"register":{"source_boxes":[[96,36,166,63],[130,146,203,170]],"search":12}}""");
            GxPartGeometry.Teach("cocjiban",req with{OutputPath=P("coc"),ConfigPath=P("coc.json"),ReferencePath=P("chips.png")});
            using var coc=new GxPartGeometry("cocjiban",P("coc")); using var movedChips=GxRegistration.Warp(chipRef,shift,Width,Height);
            var cp=coc.Split(movedChips,info);
            try { Check(cp.Count==2&&(cp[0].Outline[0]-new Point(105,42)).Length<2 && (cp[1].Outline[0]-new Point(139,152)).Length<2,"COC independently maps both source boxes");}
            finally {foreach(var p in cp)p.Dispose();}
            return 0;
        }
        finally { root.Delete(true); }
    }
}
