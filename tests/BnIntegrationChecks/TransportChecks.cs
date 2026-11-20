using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using NLog;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;

internal static class TransportChecks
{
    const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void Run()
    {
        Require(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA,
            "transport checks must run on the STA application thread");
        if (Application.Current == null)
        {
            var app = new MyVision.App();
            app.InitializeComponent();
        }
        Dispatcher dispatcher = Application.Current.Dispatcher;
        Require(dispatcher.CheckAccess(), "transport checks must own the application dispatcher");
        using var tokenSource = new CancellationTokenSource();
        using var plc = new LoopbackPlc();
        var posted = new List<DispatcherOperation>();
        DispatcherHookEventHandler onPosted = (_, e) => posted.Add(e.Operation);
        dispatcher.Hooks.OperationPosted += onPosted;
        object vm = null;
        object cycles = null;
        try
        {
            vm = RuntimeHelpers.GetUninitializedObject(typeof(WorkViewModel));
            Set(vm, "logger", LogManager.GetLogger("BnTransportChecks"));
            Set(vm, "logs", new ObservableCollection<Log>());
            Set(vm, "cts", tokenSource);
            Set(vm, "modbusFailLogAt", new ConcurrentDictionary<string, DateTime>());
            FieldInfo cyclesField = Field(vm, "bnCycles");
            cycles = Activator.CreateInstance(cyclesField.FieldType);
            cyclesField.SetValue(vm, cycles);

            var cell = new LocalizationCellInfo { CellName = "BN transport check" };
            cell.ProcessInfo.IsBnLocateMode = true;
            cell.ProcessInfo.IsModbusTrigger = true;
            cell.ProcessInfo.ModbusIp = "127.0.0.1";
            cell.ProcessInfo.ModbusPort = plc.Port;
            cell.ProcessInfo.BnTriggerAddress = "500";
            cell.ProcessInfo.BnDoneAddress = "501";
            cell.ProcessInfo.BnTriggerValue = 1;
            cell.ProcessInfo.BnDoneValue = 7;
            for (int i = 0; i < 4; i++)
            {
                var region = new RegionInfo { RegionKey = "transport-" + i, Name = "region " + i,
                    ModeIndex = 2, IsRun = true, ImageId = new List<string>() };
                region.TemplateMatchingInfo.BnResultAddress = (510 + i).ToString();
                region.TemplateMatchingInfo.BnOkValue = 101 + i;
                region.TemplateMatchingInfo.BnNgValue = -201 - i;
                cell.HalconWindowInfo.Regions.Add(region);
            }
            var poll = typeof(WorkViewModel).GetMethod("PollBnModbusTrigger", InstanceFields,
                null, new[] { typeof(LocalizationCellInfo), typeof(CancellationToken) }, null)
                ?? throw new InvalidOperationException("PollBnModbusTrigger(cell, token) was not found.");
            void Poll()
            {
                try { poll.Invoke(vm, new object[] { cell, tokenSource.Token }); }
                catch (TargetInvocationException ex) when (ex.InnerException != null)
                { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); }
            }
            object Active() => ((IDictionary)cycles)[cell];
            bool Dispatched(object active) => (bool)Field(active, "Dispatched").GetValue(active);
            BnModbusCycle Cycle(object active) => (BnModbusCycle)Field(active, "Cycle").GetValue(active);

            plc.Set(500, 1);
            plc.Set(501, 99);
            // Refuse every acknowledgement during the first poll, including any transport-level
            // automatic retry. The PLC still executes the clear before closing the connection.
            plc.DropTriggerClearResponses = true;
            Poll();
            object first = Active();
            Require(first != null && !Dispatched(first), "lost trigger-clear response must retain an undispatched cycle");
            Require(plc.Get(500) == 0 && plc.Get(501) == 0,
                "the simulated PLC must have executed both clears despite losing the trigger response");
            Require(posted.Count == 0, "capture must not be queued without a confirmed trigger clear");
            int failedClearCount = plc.WriteCount(500, 0);
            Require(failedClearCount > 0, "the lost-response fault must actually execute trigger clear");

            plc.DropTriggerClearResponses = false;
            Poll();
            Require(ReferenceEquals(first, Active()) && Dispatched(first),
                "retry must dispatch the existing cycle rather than replace the received trigger");
            Require(plc.WriteCount(500, 0) == failedClearCount + 1,
                "retry must confirm trigger clear even though the current register is already zero");
            Require(posted.Count == 1 && posted[0].Status == DispatcherOperationStatus.Pending,
                "a confirmed trigger must queue exactly one capture callback without running a camera");

            // A second PLC trigger must remain pending while this cycle is still busy.
            plc.Set(500, 1);
            Poll();
            Require(plc.Get(500) == 1 && ReferenceEquals(first, Active()) && posted.Count == 1,
                "busy polling must preserve the next PLC trigger and avoid a duplicate capture");
            BnModbusCycle cycle = Cycle(first);
            bool[] outcomes = { true, false, true, false };
            short[] expected = { 101, -202, 103, -204 };
            for (int i = 0; i < 4; i++)
            {
                cycle.ReportResult("transport-" + i, outcomes[i]);
                Require(plc.Get(510 + i) == expected[i], $"region {i} must write its configured Int16 result over TCP");
                Require(plc.Get(501) == 0, $"region {i} must not write overall completion before Finish");
                Poll();
                Require(plc.Get(500) == 1 && posted.Count == 1, $"region {i}: busy poll must not consume the next trigger");
            }
            cycle.ReportResult("transport-0", false);
            Require(plc.Get(510) == 101 && plc.WriteCount(510, 101) == 1,
                "duplicate reports must not overwrite or resend the first region result");
            cycle.Finish();
            Require(cycle.IsComplete && plc.Get(501) == 7,
                "Finish must write the configured overall completion after all four actual result writes");
            var writes = plc.Writes();
            int doneIndex = writes.FindIndex(w => w.Address == 501 && w.Value == 7);
            Require(doneIndex >= 0 && Enumerable.Range(0, 4).All(i =>
                writes.FindIndex(w => w.Address == 510 + i && w.Value == expected[i]) < doneIndex),
                "the PLC write trace must place overall completion after every regional result");
            Poll();
            Require(Active() == null && plc.Get(500) == 1 && posted.Count == 1,
                "completed-cycle removal must leave the next trigger pending until the following poll");
            Poll();
            object second = Active();
            Require(second != null && !ReferenceEquals(first, second) && Dispatched(second)
                && plc.Get(500) == 0 && plc.Get(501) == 0 && posted.Count == 2,
                "the following poll must accept the next trigger and queue exactly one new capture");
            Console.WriteLine("PASS BN loopback Modbus lost-response retry, single dispatch, per-region output and completion ordering.");
        }
        finally
        {
            tokenSource.Cancel();
            if (cycles is IDictionary dictionary)
                foreach (object active in dictionary.Values)
                    ((BnModbusCycle)Field(active, "Cycle").GetValue(active)).Cancel();
            dispatcher.Hooks.OperationPosted -= onPosted;
            foreach (var operation in posted)
                if (operation.Status == DispatcherOperationStatus.Pending) operation.Abort();
            ModbusTcpPool.CloseAll();
        }
    }

    static FieldInfo Field(object instance, string name) => instance.GetType().GetField(name, InstanceFields)
        ?? throw new InvalidOperationException($"Expected field {instance.GetType().Name}.{name} was not found.");
    static void Set(object instance, string name, object value) => Field(instance, name).SetValue(instance, value);
    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("BN transport check failed: " + message);
    }

    sealed class LoopbackPlc : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly CancellationTokenSource stop = new();
        readonly ConcurrentBag<TcpClient> clients = new();
        readonly object gate = new();
        readonly short[] registers = new short[65536];
        readonly List<(int Address, short Value)> writes = new();
        readonly Task acceptTask;
        public volatile bool DropTriggerClearResponses;
        public int Port { get; }

        public LoopbackPlc()
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            acceptTask = Accept();
        }
        public void Set(int address, short value) { lock (gate) registers[address] = value; }
        public short Get(int address) { lock (gate) return registers[address]; }
        public int WriteCount(int address, short value)
        { lock (gate) return writes.Count(w => w.Address == address && w.Value == value); }
        public List<(int Address, short Value)> Writes() { lock (gate) return new(writes); }

        async Task Accept()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    TcpClient client = await listener.AcceptTcpClientAsync(stop.Token);
                    clients.Add(client);
                    _ = Serve(client);
                }
            }
            catch (OperationCanceledException) { }
            catch (SocketException) when (stop.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
        }

        async Task Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    while (!stop.IsCancellationRequested)
                    {
                        byte[] header = new byte[7];
                        await stream.ReadExactlyAsync(header, stop.Token);
                        int length = Read16(header, 4) - 1;
                        if (length <= 0 || length > 260) throw new InvalidDataException("Invalid MBAP length.");
                        byte[] pdu = new byte[length];
                        await stream.ReadExactlyAsync(pdu, stop.Token);
                        int address = Read16(pdu, 1);
                        byte[] response;
                        bool drop = false;
                        lock (gate)
                        {
                            if (pdu[0] == 3)
                            {
                                int count = Read16(pdu, 3);
                                response = new byte[2 + 2 * count];
                                response[0] = 3; response[1] = (byte)(2 * count);
                                for (int i = 0; i < count; i++) Put16(response, 2 + 2 * i, (ushort)registers[address + i]);
                            }
                            else if (pdu[0] == 6 || pdu[0] == 16)
                            {
                                int count = pdu[0] == 6 ? 1 : Read16(pdu, 3);
                                for (int i = 0; i < count; i++)
                                {
                                    short value = unchecked((short)Read16(pdu, pdu[0] == 6 ? 3 : 6 + 2 * i));
                                    registers[address + i] = value;
                                    writes.Add((address + i, value));
                                    drop |= address + i == 500 && value == 0 && DropTriggerClearResponses;
                                }
                                response = pdu.Take(5).ToArray();
                            }
                            else response = new byte[] { (byte)(pdu[0] | 0x80), 1 };
                        }
                        if (drop) return;
                        Put16(header, 4, response.Length + 1);
                        await stream.WriteAsync(header, stop.Token);
                        await stream.WriteAsync(response, stop.Token);
                    }
                }
                catch (EndOfStreamException) { }
                catch (IOException) { }
                catch (SocketException) { }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
            }
        }
        static int Read16(byte[] data, int offset) => (data[offset] << 8) | data[offset + 1];
        static void Put16(byte[] data, int offset, int value)
        { data[offset] = (byte)(value >> 8); data[offset + 1] = (byte)value; }
        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
            foreach (TcpClient client in clients) client.Dispose();
            try { acceptTask.GetAwaiter().GetResult(); } finally { stop.Dispose(); }
        }
    }
}
