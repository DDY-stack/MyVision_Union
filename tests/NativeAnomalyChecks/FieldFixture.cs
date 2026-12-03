using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

// Genuine torch.save ZIP storage/pickle layout with analytically known features and statistics.
internal static class FieldFixture
{
    sealed record Tensor(string Key, int[] Shape, string DType, byte[] Data);
    static byte[] FloatBytes(float[] numbers) => System.Runtime.InteropServices.MemoryMarshal.AsBytes(numbers.AsSpan()).ToArray();
    internal static void Write(string root, int mode, string reference, string annotation)
    {
        bool gaussian=mode==7;
        var config=gaussian?(object)new {board=new{name="TIA",reference_image=reference,reference_json=annotation,inset=0},
                         padim=new{target_size=new[]{64,64},backbone="resnet18",layers=new[]{"layer1"},n_features=2}}:
            new {geliqi=new {patchcore=new{target_size=new[]{64,64},backbone="resnet18",layers=new[]{"layer1"},num_neighbors=1}}};
        File.WriteAllText(Path.Combine(root,"config.json"),JsonSerializer.Serialize(config));
        File.WriteAllText(Path.Combine(root,"threshold.json"),JsonSerializer.Serialize(new{threshold=gaussian?.47:2}));
        var state=new List<Tensor>();
        void Floats(string key,int[] shape,float[] values) =>state.Add(new(key,shape,"Float",FloatBytes(values)));
        const string prefix="model.feature_extractor.feature_extractor.";
        void Conv(string name,int[] shape) => Floats(prefix+name+".weight",shape,new float[shape.Aggregate(1,(a,b)=>a*b)]);
        void Norm(string name)
        {
            foreach (string suffix in new[]{"weight","bias","running_mean","running_var"})
            {
                var data=new float[64];
                if (suffix=="running_var") Array.Fill(data,1);
                if (name=="layer1.1.bn2" && suffix=="bias") {data[8]=1;data[15]=2;}
                Floats(prefix+name+"."+suffix,[64],data);
            }
        }
        Conv("conv1",[64,3,7,7]); Norm("bn1");
        for(int b=0;b<2;b++)
            for(int layer=1;layer<=2;layer++)
            {
                Conv($"layer1.{b}.conv{layer}",[64,64,3,3]);
                Norm($"layer1.{b}.bn{layer}");
            }
        if (gaussian)
        {
            state.Add(new("model.idx",[2],"Long",BitConverter.GetBytes(15L).Concat(BitConverter.GetBytes(8L)).ToArray()));
            const int patches=256;
            Floats("model.gaussian.mean",[2,patches],Enumerable.Repeat(.25f,patches).Concat(Enumerable.Repeat(.5f,patches)).ToArray());
            Floats("model.gaussian.inv_covariance",[patches,2,2],Enumerable.Range(0,patches).SelectMany(_=>new float[]{4,1,1,1}).ToArray());
            foreach(string scale in new[]{"image","pixel"})
            {
                Floats("post_processor."+scale+"_min",[],[0]); Floats("post_processor."+scale+"_max",[],[8]);
                Floats("post_processor._"+scale+"_threshold",[],[4]);
            }
        }
        else Floats("model.memory_bank",[1,64],new float[64]);
        using var zip=ZipFile.Open(Path.Combine(root,gaussian?"padim.pt":"patchcore.pt"),ZipArchiveMode.Create);
        using var pickle=new MemoryStream();
        using var writer=new BinaryWriter(pickle,Encoding.UTF8,true);
        void Op(char c)=>writer.Write((byte)c);
        void Text(string s) {Op('X'); var bytes=Encoding.UTF8.GetBytes(s);writer.Write(bytes.Length);writer.Write(bytes);}
        void Int(int i) {Op('J');writer.Write(i);}
        void Tuple(int[] dims) {Op('(');foreach(int d in dims)Int(d);Op('t');}
        void Global(string module,string name) {Op('c');writer.Write(Encoding.ASCII.GetBytes(module+"\n"+name+"\n"));}
        writer.Write(new byte[]{0x80,2}); Op('}'); Op('(');
        for (int i=0;i<state.Count;i++)
        {
            var t=state[i]; string id=i.ToString();
            using(var data=zip.CreateEntry("weights/data/"+id,CompressionLevel.Fastest).Open())data.Write(t.Data);
            Text(t.Key); Global("torch._utils","_rebuild_tensor_v2"); Op('(');
            Op('('); Text("storage"); Global("torch",t.DType+"Storage"); Text(id); Text("cpu");
            Int(t.Shape.Aggregate(1,(a,b)=>a*b)); Op('t'); Op('Q'); Int(0);
            Tuple(t.Shape);
            var strides=new int[t.Shape.Length];
            for(int j=t.Shape.Length-1, stride=1;j>=0;j--) {strides[j]=stride;stride*=t.Shape[j];}
            Tuple(strides);writer.Write((byte)0x89);Op('}');Op('t');Op('R');
        }
        Op('u');Op('.');writer.Flush();
        using var record=zip.CreateEntry("weights/data.pkl").Open();pickle.WriteTo(record);
    }
}
