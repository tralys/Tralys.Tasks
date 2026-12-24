using System.Runtime.ExceptionServices;

namespace Tralys.Tasks.Testing;

/// <summary>Runs every pump it is given on the thread that steps it, and only while it steps: <see cref="Step"/>
/// passes over them in the order they started until a whole pass moves nothing. A pump's loop is that thread for
/// the length of its pass and no thread between passes, so nothing reaches a loop except through its queue. What ends a
/// pump is told to it, as on any host, and then leaves the step, or no test would hear of it.</summary>
public sealed class SteppedPumpHost : IPumpHost
{
    /// <summary>The passes one step may take before it fails as a livelock.</summary>
    public const int PassLimit = 256;

    readonly PolledPumpHost _pumps;
    readonly List<Exception> _faults = [];

    /// <summary>Makes a host with no pumps.</summary>
    public SteppedPumpHost() => _pumps = new(_faults.Add);

    /// <summary>Always: what ends a pump leaves <see cref="Step"/>.</summary>
    public bool HearsFaults => _pumps.HearsFaults;

    /// <inheritdoc/>
    public IPumpRun Start(IParkingPump pump) => _pumps.Start(pump);

    /// <inheritdoc/>
    public IPumpRun Start(IAwaitingPump pump) => _pumps.Start(pump);

    /// <summary>Steps a pump no production host runs, such as a test's in-memory wire.</summary>
    public IPumpRun Add(IPump pump) => _pumps.Add(pump);

    /// <summary>Passes over every pump until one whole pass moves nothing.</summary>
    /// <exception cref="InvalidOperationException">They were still moving after <see cref="PassLimit"/>
    /// passes.</exception>
    /// <exception cref="AggregateException">More than one fault came of one pass; a lone one leaves as it
    /// is.</exception>
    public void Step()
    {
        for (var pass = 0; pass < PassLimit; pass++)
        {
            if (!Pass())
                return;
        }

        throw new InvalidOperationException(
            $"The pumps did not settle within {PassLimit} passes; still moving: "
                + string.Join(", ", _pumps.Moving)
        );
    }

    bool Pass()
    {
        var moved = false;
        try
        {
            moved = _pumps.Poll();
        }
        catch (Exception fault)
        {
            _faults.Add(fault);
        }

        if (_faults.Count == 0)
            return moved;

        Exception[] thrown = [.. _faults];
        _faults.Clear();
        if (thrown is [var only])
            ExceptionDispatchInfo.Throw(only);
        throw new AggregateException(thrown);
    }
}
