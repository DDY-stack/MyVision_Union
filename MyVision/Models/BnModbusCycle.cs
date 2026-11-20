using System;
using System.Collections.Generic;

namespace MyVision.Models;

/// <summary>A snapshot of one region's output configuration for a BN trigger.</summary>
public sealed class BnRegionOutput
{
    public BnRegionOutput(string key, string name, string address, short okValue, short ngValue)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("A region key is required.", nameof(key));
        if (string.IsNullOrWhiteSpace(address))
            throw new ArgumentException("A result address is required.", nameof(address));

        Key = key;
        Name = name ?? string.Empty;
        Address = address;
        OkValue = okValue;
        NgValue = ngValue;
    }

    public string Key { get; }
    public string Name { get; }
    public string Address { get; }
    public short OkValue { get; }
    public short NgValue { get; }
}

/// <summary>
/// Coordinates region result writes and the final completion write for one BN trigger.
/// Configuration and the first reported result of each region remain fixed for the cycle.
/// </summary>
public sealed class BnModbusCycle
{
    private sealed class RegionState
    {
        public RegionState(BnRegionOutput output) => Output = output;

        public BnRegionOutput Output { get; }
        public bool Reported { get; set; }
        public short Value { get; set; }
        public bool Written { get; set; }
    }

    private readonly object sync = new object();
    private readonly Dictionary<string, RegionState> regions = new Dictionary<string, RegionState>(StringComparer.Ordinal);
    private readonly List<RegionState> orderedRegions = new List<RegionState>();
    private readonly string doneAddress;
    private readonly short doneValue;
    private readonly Func<string, short, bool> write;
    private bool finished;
    private bool complete;
    private bool cancelled;

    public BnModbusCycle(IEnumerable<BnRegionOutput> outputs, string doneAddress, short doneValue,
        Func<string, short, bool> write)
    {
        if (outputs == null)
            throw new ArgumentNullException(nameof(outputs));
        if (string.IsNullOrWhiteSpace(doneAddress))
            throw new ArgumentException("A completion address is required.", nameof(doneAddress));
        this.write = write ?? throw new ArgumentNullException(nameof(write));
        this.doneAddress = doneAddress;
        this.doneValue = doneValue;

        foreach (BnRegionOutput output in outputs)
        {
            if (output == null)
                throw new ArgumentException("Region outputs cannot contain null.", nameof(outputs));
            var state = new RegionState(output);
            if (!regions.TryAdd(output.Key, state))
                throw new ArgumentException("Region keys must be unique.", nameof(outputs));
            orderedRegions.Add(state);
        }
    }

    public bool IsComplete
    {
        get { lock (sync) return complete && !cancelled; }
    }

    public bool ContainsRegion(string key)
    {
        lock (sync)
            return key != null && regions.ContainsKey(key);
    }

    public void ReportResult(string key, bool ok)
    {
        lock (sync)
        {
            if (cancelled || complete || finished || key == null ||
                !regions.TryGetValue(key, out RegionState state) || state.Reported)
                return;

            state.Reported = true;
            state.Value = ok ? state.Output.OkValue : state.Output.NgValue;
            state.Written = TryWrite(state.Output.Address, state.Value);
            // Completion belongs to Finish, after all region execution has returned.
        }
    }

    public void Finish()
    {
        lock (sync)
        {
            if (cancelled || complete)
                return;

            finished = true;
            foreach (RegionState state in orderedRegions)
            {
                if (!state.Reported)
                {
                    state.Reported = true;
                    state.Value = state.Output.NgValue;
                }
            }
            FlushPending();
        }
    }

    public void Retry()
    {
        lock (sync)
        {
            if (!cancelled && !complete)
                FlushPending();
        }
    }

    public void Cancel()
    {
        lock (sync)
            cancelled = true;
    }

    // Called under the same lock as Cancel: after Cancel returns, no new writes can start.
    private void FlushPending()
    {
        foreach (RegionState state in orderedRegions)
        {
            if (cancelled)
                return;
            if (state.Reported && !state.Written)
                state.Written = TryWrite(state.Output.Address, state.Value);
        }

        if (cancelled || !finished)
            return;
        foreach (RegionState state in orderedRegions)
        {
            if (!state.Written)
                return;
        }

        complete = TryWrite(doneAddress, doneValue);
    }

    private bool TryWrite(string address, short value)
    {
        try
        {
            return !cancelled && write(address, value);
        }
        catch (Exception)
        {
            // A failed connection or writer exception must not discard this pending result.
            return false;
        }
    }
}
