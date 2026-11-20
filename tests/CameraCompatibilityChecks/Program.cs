using GxIAPINET;
using HalconDotNet;
using MyVision.Models.Camera;
using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using Prism.DryIoc;
using Prism.Ioc;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

internal static class Program
{
    static int passed;
    static readonly Type Converter = typeof(DahengCameraDevice).Assembly.GetType("MyVision.Models.Camera.DahengImageConverter");

    [STAThread]
    static void Main(string[] args)
    {
        CheckConversion();
        CheckAcquisition();
        CheckAcquisitionFinalization();
        CheckPreview();
        CheckUiPreview();
        CheckProjectConfiguration();
        if (args.Contains("--sdk"))
        {
            var sdk = typeof(DahengCameraDevice).Assembly.GetType("MyVision.Models.Camera.DahengSdk");
            var devices = (System.Collections.ICollection)sdk.GetMethod("EnumDevices").Invoke(null, null);
            Console.WriteLine($"Galaxy SDK initialized and enumerated successfully: {devices.Count} device(s).");
            Require(true, "native SDK load and enumeration");
        }
        Console.WriteLine($"PASS {passed} camera compatibility checks.");
    }

    static HObject Convert(IBaseData frame) => (HObject)Converter.GetMethod("ToHObject").Invoke(null, new object[] { frame });

    static void CheckConversion()
    {
        using var mono = new TestImage(GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_MONO8, 2, 1, 17, 203);
        using var monoImage = Convert(mono);
        mono.Destroy();
        HOperatorSet.CountChannels(monoImage, out HTuple monoChannels);
        HOperatorSet.GetGrayval(monoImage, 0, 1, out HTuple gray);
        Require(monoChannels.I == 1 && gray.I == 203, "Mono8 remains grayscale and survives SDK buffer destruction");

        using var color = new TestImage(GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_BAYER_RG8, 1, 1, 230, 61, 12);
        using var colorImage = Convert(color);
        color.Destroy();
        HOperatorSet.GetGrayval(colorImage, 0, 0, out HTuple rgb);
        Require(rgb.Length == 3 && rgb[0].I == 230 && rgb[1].I == 61 && rgb[2].I == 12,
            "converted RGB channels preserve order and own their pixels");

        foreach (var entry in new[] {
            (GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_MONO10, GX_VALID_BIT_LIST.GX_BIT_2_9),
            (GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_MONO12_PACKED, GX_VALID_BIT_LIST.GX_BIT_4_11),
            (GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_MONO14, GX_VALID_BIT_LIST.GX_BIT_6_13),
            (GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_BAYER_RG16, GX_VALID_BIT_LIST.GX_BIT_8_15) })
        {
            using var frame = new TestImage(entry.Item1, 1, 1, 130, 41, 7);
            using var image = Convert(frame);
            Require(frame.LastBits == entry.Item2, $"{entry.Item1} selects the correct eight valid bits");
        }
        using var failed = new TestImage(GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_MONO8, 1, 1, 0) { Failed = true };
        Require(Convert(failed) == null && Convert(null) == null, "incomplete or absent frames are rejected");
    }

    static void CheckAcquisition()
    {
        var stream = new TestStream();
        var features = new TestFeatures();
        var observer = new TestObserver();
        var camera = NewCamera(stream, features, observer);
        features.Events = stream.Events;
        using var first = camera.GetHImage(1200);
        using var second = camera.GetHImage(1500);
        Require(stream.Events.Take(3).SequenceEqual(new[] { "StartGrab", "AcquisitionStart", "Flush" }), "start the stream before triggering");
        Require(stream.Events.Count(e => e == "TriggerSoftware") == 2 && stream.Frames.All(f => f.Destroyed),
            "each production grab triggers a fresh image and destroys its SDK image");
        Require(stream.Events.TakeLast(3).SequenceEqual(new[] { "Flush", "TriggerSoftware", "GetImage" }) && stream.LastTimeout == 1500,
            "flush queued frames before each trigger and honor timeout");

        camera.Snap();
        Require(observer.Count == 1 && observer.LastGray == 173, "soft trigger once publishes a preview frame");
        stream.Timeout = true;
        Require(camera.GetHImage(10) == null, "SDK timeout returns null without a dialog");
        stream.Timeout = false;
        camera.SetParameter(new CameraParameter { Exposure = 999999, Gain = 0 });
        Require(camera.Config.Exposure == 10000 && camera.Config.Gain == 1
            && features.Enums["ExposureAuto"].Value == "Off" && features.Enums["GainAuto"].Value == "Off",
            "manual exposure/gain disable auto and save values within the device range");

        stream.FailStop = true;
        camera.Close();
        Require(!camera.IsOpen && !camera.IsSnap && stream.Closed, "close still closes the stream when stopping fails");
        camera.Close();
        Require(!camera.IsOpen, "repeated close is safe");
    }

    static void CheckPreview()
    {
        var stream = new TestStream();
        var features = new TestFeatures();
        var observer = new TestObserver();
        var camera = NewCamera(stream, features, observer);
        camera.ChangeMode(true);
        Require(camera.Continuous && camera.IsSnap && stream.RegisterCount == 1
            && features.Enums["TriggerMode"].Value == "Off", "continuous preview registers its callback with triggering disabled");
        using var frame = new TestImage(GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_MONO8, 1, 1, 98);
        stream.Callback(null, new TestFrame(frame));
        Require(observer.Count == 1 && observer.LastGray == 98, "preview callback publishes an owned HALCON image");
        Require(camera.GetHImage(10) == null, "polling never competes with a preview callback");
        camera.Stop();
        camera.Start();
        Require(stream.RegisterCount == 2 && stream.UnregisterCount == 1, "stop/start restores exactly one preview callback");
        camera.ChangeMode(false);
        Require(!camera.Continuous && !camera.IsSnap && stream.Callback == null
            && features.Enums["TriggerMode"].Value == "On" && features.Enums["TriggerSource"].Value == "Software",
            "leaving preview unregisters callbacks and restores software-triggered polling");
        using var image = camera.GetHImage(100);
        Require(image != null && camera.IsSnap && stream.RegisterCount == 2, "production grabbing restarts without registering a callback");
        camera.Close();
    }

    static void CheckAcquisitionFinalization()
    {
        var (control, controlState) = ReleaseFinalizableFrame(false);
        var (captured, capturedState) = ReleaseFinalizableFrame(true);
        var (rejected, rejectedState) = ReleaseFinalizableFrame(true, true);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Require(!control.IsAlive && controlState.FinalizerCount == 1 && controlState.DestroyCount == 2,
            "regression fixture reproduces the SDK finalizer repeating manual destruction");
        Require(!captured.IsAlive && capturedState.FinalizerCount == 0 && capturedState.DestroyCount == 1,
            "single-shot SDK images are destroyed exactly once after garbage collection");
        Require(!rejected.IsAlive && rejectedState.FinalizerCount == 0 && rejectedState.DestroyCount == 1,
            "rejected single-shot SDK images are destroyed exactly once after garbage collection");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static (WeakReference, ImageLifetimeState) ReleaseFinalizableFrame(bool capture, bool failed = false)
    {
        var state = new ImageLifetimeState();
        if (!capture)
        {
            var frame = new FinalizingTestImage(state);
            frame.Destroy();
            return (new WeakReference(frame), state);
        }

        var stream = new TestStream { ImageFactory = () => new FinalizingTestImage(state) { Failed = failed } };
        var camera = NewCamera(stream, new TestFeatures(), new TestObserver());
        using var image = camera.GetHImage(100);
        if (failed)
            Require(image == null, "incomplete single-shot SDK images return no HALCON image");
        var reference = new WeakReference(stream.Frames.Single());
        stream.Frames.Clear();
        camera.Close();
        return (reference, state);
    }

    static DahengCameraDevice NewCamera(TestStream stream, TestFeatures features, TestObserver observer)
    {
        var camera = new DahengCameraDevice(observer) { IsOpen = true, Name = "TEST-SN" };
        foreach (var field in new[] { ("stream", (object)stream), ("features", (object)features), ("softwareTrigger", (object)true) })
            typeof(DahengCameraDevice).GetField(field.Item1, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(camera, field.Item2);
        return camera;
    }

    static void CheckUiPreview()
    {
        var app = new System.Windows.Application();
        var stream = new TestStream();
        var observer = new TestObserver();
        var camera = NewCamera(stream, new TestFeatures(), observer);
        camera.ChangeMode(true);
        using var data = new TestImage(GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_MONO8, 1, 1, 91);
        Require(Task.Run(() => stream.Callback(null, new TestFrame(data))).Wait(2000),
            "SDK callback returns without waiting for the UI thread");
        camera.Stop();
        DrainUi();
        Require(observer.Count == 0, "queued preview frames are discarded after stop");
        camera.Start();
        Task.Run(() => {
            stream.Callback(null, new TestFrame(data));
            stream.Callback(null, new TestFrame(data));
        }).Wait();
        DrainUi();
        Require(observer.Count == 1 && observer.LastGray == 91, "slow UI keeps at most one pending preview frame");
        using var failed = new TestImage(GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_MONO8, 1, 1, 0) { Failed = true };
        Task.Run(() => {
            stream.Callback(null, new TestFrame(failed));
            stream.Callback(null, new TestFrame(data));
        }).Wait();
        DrainUi();
        Require(observer.Count == 2, "an invalid preview frame does not block subsequent callbacks");
        camera.Close();
    }

    static void DrainUi()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background, new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    static void CheckProjectConfiguration()
    {
        var container = new DryIocContainerExtension();
        ContainerLocator.SetContainerExtension(() => container);
        var hik = new TestCamera { Name = "HIK-SN", DisplayName = "HIK-SN|model|HikVision" };
        var daheng = new TestCamera { Name = "DH-SN", DisplayName = "DH-SN|model|Daheng" };
        container.RegisterInstance<ICameraManager>(new TestManager(hik), "HikVision");
        container.RegisterInstance<ICameraManager>(new TestManager(daheng), "Daheng");
        var global = GlobalData.Instance;
        var originalProject = global.proInfo;
        string originalBrand = global.sysInfo.CameraType;
        var service = new CameraService();
        try
        {
            global.proInfo = new ProInfo();
            global.sysInfo.CameraType = "MindVision";
            var hikConfig = new CameraInfo { SerialNumber = hik.Name, CameraType = "HikVision", Exposure = 777 };
            var dhConfig = new CameraInfo { SerialNumber = daheng.Name, CameraType = "Daheng", Exposure = 888 };
            global.proInfo.NeedOpenedCameraList.Add(hikConfig);
            global.proInfo.NeedOpenedCameraList.Add(dhConfig);
            var opened = service.OpenProjectCameras();
            Require(opened.Count == 2 && ReferenceEquals(hik.ConfigAtConnect, hikConfig)
                && ReferenceEquals(daheng.ConfigAtConnect, dhConfig),
                "project startup opens each saved brand and applies its configuration before connecting");

            global.proInfo.NeedOpenedCameraList.Clear();
            hik.Config = new CameraInfo { Exposure = 321 };
            var viewModel = new CameraViewModel(service) { DevSelectedIndex = 0 };
            viewModel.AddOpenedCmd.Execute();
            viewModel.AddOpenedCmd.Execute();
            Require(global.proInfo.NeedOpenedCameraList.Count == 1 && hik.Config.SerialNumber == hik.Name
                && hik.Config.CameraType == "HikVision" && hik.Config.Exposure == 321,
                "saving a camera retains its serial, actual brand and parameters without duplicates");
        }
        finally
        {
            service.CloseAllDevice();
            global.proInfo = originalProject;
            global.sysInfo.CameraType = originalBrand;
        }
    }

    static void Require(bool success, string name)
    {
        if (!success) throw new InvalidOperationException("FAIL " + name);
        passed++;
        Console.WriteLine("PASS " + name);
    }
}

sealed class TestObserver : ICameraObservable
{
    public int Count;
    public int LastGray;
    public void Add(ICameraObserver observer) { }
    public void Remove(ICameraObserver observer) { }
    public void Notify(CameraFrame frame)
    {
        Count++;
        HOperatorSet.GetGrayval(frame.Image, 0, 0, out HTuple gray);
        LastGray = gray.I;
    }
}

class TestImage : ImageStub, IDisposable
{
    readonly GX_PIXEL_FORMAT_ENTRY format;
    readonly ulong width, height;
    IntPtr buffer;
    readonly int length;
    public bool Destroyed;
    public bool Failed;
    public GX_VALID_BIT_LIST LastBits;
    public TestImage(GX_PIXEL_FORMAT_ENTRY format, ulong width, ulong height, params byte[] bytes)
    {
        this.format = format;
        this.width = width;
        this.height = height;
        length = bytes.Length;
        buffer = Marshal.AllocHGlobal(length);
        Marshal.Copy(bytes, 0, buffer, length);
    }
    public override GX_FRAME_STATUS_LIST GetStatus() => Failed ? (GX_FRAME_STATUS_LIST)(-1) : GX_FRAME_STATUS_LIST.GX_FRAME_STATUS_SUCCESS;
    public override ulong GetWidth() => width;
    public override ulong GetHeight() => height;
    public override GX_PIXEL_FORMAT_ENTRY GetPixelFormat() => format;
    public override IntPtr GetBuffer() => buffer;
    public override IntPtr ConvertToRaw8(GX_VALID_BIT_LIST bits) { LastBits = bits; return buffer; }
    public override IntPtr ConvertToRGB24(GX_VALID_BIT_LIST bits, GX_BAYER_CONVERT_TYPE_LIST type, bool flip) { LastBits = bits; return buffer; }
    public override void Destroy()
    {
        Destroyed = true;
        Dispose();
    }
    public void Dispose()
    {
        if (buffer == IntPtr.Zero) return;
        Marshal.Copy(new byte[length], 0, buffer, length);
        Marshal.FreeHGlobal(buffer);
        buffer = IntPtr.Zero;
    }
}

sealed class ImageLifetimeState
{
    public int DestroyCount;
    public int FinalizerCount;
}

sealed class FinalizingTestImage(ImageLifetimeState state)
    : TestImage(GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_MONO8, 1, 1, 173)
{
    public override void Destroy()
    {
        Interlocked.Increment(ref state.DestroyCount);
        base.Destroy();
    }

    ~FinalizingTestImage()
    {
        Interlocked.Increment(ref state.FinalizerCount);
        Destroy();
    }
}

sealed class TestFrame(TestImage image) : FrameStub
{
    public override GX_FRAME_STATUS_LIST GetStatus() => image.GetStatus();
    public override ulong GetWidth() => image.GetWidth();
    public override ulong GetHeight() => image.GetHeight();
    public override GX_PIXEL_FORMAT_ENTRY GetPixelFormat() => image.GetPixelFormat();
    public override IntPtr GetBuffer() => image.GetBuffer();
}

sealed class TestStream : StreamStub
{
    public List<string> Events = new();
    public List<TestImage> Frames = new();
    public Func<TestImage> ImageFactory = () => new TestImage(GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_MONO8, 1, 1, 173);
    public CaptureDelegate Callback;
    public int RegisterCount, UnregisterCount;
    public uint LastTimeout;
    public bool Timeout, FailStop, Closed;
    public override void StartGrab() => Events.Add("StartGrab");
    public override void StopGrab() { Events.Add("StopGrab"); if (FailStop) throw new IOException("simulated unplug"); }
    public override void Close() => Closed = true;
    public override void FlushQueue() => Events.Add("Flush");
    public override void RegisterCaptureCallback(object user, CaptureDelegate callback) { Callback = callback; RegisterCount++; }
    public override void UnregisterCaptureCallback() { Callback = null; UnregisterCount++; }
    public override IImageData GetImage(uint timeout)
    {
        Events.Add("GetImage");
        LastTimeout = timeout;
        if (Timeout) throw new CGalaxyException((int)GX_STATUS_LIST.GX_STATUS_TIMEOUT, "timeout");
        var frame = ImageFactory();
        Frames.Add(frame);
        return frame;
    }
}

sealed class TestFeatures : FeaturesStub
{
    public List<string> Events = new();
    public Dictionary<string, TestEnum> Enums = new();
    public override bool IsImplemented(string name) => true;
    public override IEnumFeature GetEnumFeature(string name)
    {
        if (!Enums.ContainsKey(name)) Enums[name] = new TestEnum();
        return Enums[name];
    }
    public override ICommandFeature GetCommandFeature(string name) => new TestCommand(() => Events.Add(name));
    public override IFloatFeature GetFloatFeature(string name) => new TestFloat();
}

sealed class TestEnum : EnumStub
{
    public string Value;
    public override List<string> GetEnumEntryList() => new() { "FrameStart", "LineStart" };
    public override string GetValue() => Value;
    public override void SetValue(string value) => Value = value;
}

sealed class TestCommand(Action action) : CommandStub
{
    public override void Execute() => action();
}

sealed class TestFloat : FloatStub
{
    double value;
    public override double GetMin() => 1;
    public override double GetMax() => 10000;
    public override double GetValue() => value;
    public override void SetValue(double value) => this.value = value;
}

sealed class TestManager(TestCamera camera) : ICameraManager
{
    public List<string> DisplayNameList { get; set; } = new() { camera.DisplayName };
    public List<string> SnList { get; set; } = new() { camera.Name };
    public List<ICameraDevice> GetCameraList(bool showEmptyMessage = true) => new() { camera };
    public ICameraDevice GetCameraByConfig(CameraInfo config) => camera;
    public void CloseAllDevice() => camera.Close();
}

sealed class TestCamera : ICameraDevice
{
    public string Name { get; set; }
    public string DisplayName { get; set; }
    public bool IsSnap { get; set; }
    public bool IsOpen { get; set; }
    public bool Continuous { get; set; }
    public CameraInfo Config { get; set; } = new();
    public CameraInfo ConfigAtConnect;
    public void Connect(string sn) { ConfigAtConnect = Config; IsOpen = true; }
    public void Start() => IsSnap = true;
    public void Stop() => IsSnap = false;
    public void Snap() { }
    public HObject GetHImage(uint timeout) => null;
    public void ChangeMode(bool continuous) => Continuous = continuous;
    public void Close() { IsOpen = false; IsSnap = false; }
    public void SetParameter(CameraParameter parameter) { }
    public void SetTriggerMode(int mode) { }
}
