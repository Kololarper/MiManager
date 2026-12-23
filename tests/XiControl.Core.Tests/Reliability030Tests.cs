using FluentAssertions;
using XiControl.Config;
using XiControl.Extensions;
using XiControl.SystemIntegration;
using XiControl.Wmi;
using Xunit;

namespace XiControl.Tests;

public sealed class Reliability030Tests
{
    [Fact]
    public async Task CoalescedAsyncWriter_SerializesWrites_AndGuaranteesFinalValue()
    {
        var written = new List<int>();
        var firstEntered = new ManualResetEventSlim(false);
        var releaseFirst = new ManualResetEventSlim(false);
        int activeWriters = 0;
        int maxConcurrent = 0;

        using var writer = new CoalescedAsyncWriter<int>(v =>
        {
            int cur = Interlocked.Increment(ref activeWriters);
            if (cur > maxConcurrent) maxConcurrent = cur;
            try
            {
                lock (written) written.Add(v);
                if (v == 1)
                {
                    firstEntered.Set();
                    releaseFirst.Wait(TimeSpan.FromSeconds(5));
                }
            }
            finally
            {
                Interlocked.Decrement(ref activeWriters);
            }
        }, "TestWriter");

        writer.Enqueue(1);
        firstEntered.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

        // Enqueue burst while first write is in flight
        for (int i = 2; i <= 100; i++)
            writer.Enqueue(i);

        releaseFirst.Set();

        var deadline = Environment.TickCount64 + 3000;
        while (Environment.TickCount64 < deadline)
        {
            lock (written)
            {
                if (written.Count >= 2 && written[^1] == 100) break;
            }
            await Task.Delay(15);
        }

        maxConcurrent.Should().Be(1);
        lock (written)
        {
            written[^1].Should().Be(100);
            written.Count.Should().BeLessThan(100);
        }
    }

    [Fact]
    public async Task UiTimer_PreventsOverlappingCallbacksWhenDispatcherStalls()
    {
        int postedCount = 0;
        var gate = new ManualResetEventSlim(false);
        var firstPosted = new ManualResetEventSlim(false);
        int tickCalls = 0;

        UiDispatcher.Attach(work =>
        {
            Interlocked.Increment(ref postedCount);
            firstPosted.Set();
            _ = Task.Run(() =>
            {
                gate.Wait(TimeSpan.FromSeconds(5));
                work();
            });
        });

        try
        {
            using var timer = new UiTimer { Interval = 20 };
            timer.Tick += () => Interlocked.Increment(ref tickCalls);
            timer.Start();

            firstPosted.Wait(TimeSpan.FromSeconds(2)).Should().BeTrue();
            await Task.Delay(120);

            // While the first callback is blocked on the UI thread, subsequent timer fires must be coalesced
            Volatile.Read(ref postedCount).Should().Be(1);

            gate.Set();
            await Task.Delay(80);
            Volatile.Read(ref tickCalls).Should().BeGreaterThanOrEqualTo(1);
            Volatile.Read(ref postedCount).Should().BeGreaterThanOrEqualTo(2);
        }
        finally
        {
            gate.Set();
            UiDispatcher.AttachCurrentContext();
        }
    }

    [Fact]
    public async Task EnergySaverSync_CoalescesRapidModeBurst_AndRecoversOnFactoryResetStartup()
    {
        var forkCfg = new ForkConfig { EnergySaverEcoSync = false };
        var mifs = new FakeMifsClient { Mode = PerfMode.Auto };
        var power = new FakePowerEvents();
        var recovery = new InMemoryRecoveryStore();
        recovery.Save(new EnergySaverRecoveryState
        {
            SchemeGuid = Guid.NewGuid(),
            OriginalDcThreshold = 25,
            OriginalAcThreshold = 0,
            ForcedActive = true,
        });

        bool osSaver = true;
        int writeCount = 0;

        using var sync = new EnergySaverSync(
            forkCfg,
            m => mifs.Mode = m,
            mifs,
            power,
            readOsSaver: () => osSaver,
            writeOsSaver: on => { osSaver = on; writeCount++; },
            isThreshold100: () => osSaver,
            postUi: a => a(),
            runBg: a => a(),
            nowTick: () => 50_000,
            resumeSettleMs: 0,
            recoveryStore: recovery,
            delayAsync: (_, _) => Task.CompletedTask);

        // Simulating startup after Factory Reset wiped extensions.json (EnergySaverEcoSync = false),
        // recovery store in LocalAppData still triggers threshold restoration!
        sync.RecoverIfNeededOnStartup();
        osSaver.Should().BeFalse();
        writeCount.Should().Be(1);

        // Now verify async coalescing under concurrent Task.Run execution
        forkCfg.EnergySaverEcoSync = true;
        var started = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var secondDone = new ManualResetEventSlim(false);
        var writes = new List<bool>();
        long tick = 60_000;

        using var asyncSync = new EnergySaverSync(
            forkCfg,
            m => mifs.Mode = m,
            mifs,
            power,
            readOsSaver: () => osSaver,
            writeOsSaver: on =>
            {
                int count;
                lock (writes)
                {
                    writes.Add(on);
                    count = writes.Count;
                }
                if (count == 1)
                {
                    started.Set();
                    release.Wait(TimeSpan.FromSeconds(5));
                }
                osSaver = on;
                if (!on) secondDone.Set();
            },
            isThreshold100: () => osSaver,
            postUi: a => a(),
            runBg: null,
            nowTick: () => Interlocked.Read(ref tick),
            resumeSettleMs: 0,
            recoveryStore: new InMemoryRecoveryStore(),
            delayAsync: (_, _) => Task.CompletedTask);

        asyncSync.OnPerfModeChanged(PerfMode.Eco);
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        asyncSync.OnPerfModeChanged(PerfMode.Turbo);
        asyncSync.OnPerfModeChanged(PerfMode.Balance);
        asyncSync.OnPerfModeChanged(PerfMode.Eco);
        asyncSync.OnPerfModeChanged(PerfMode.Auto); // Final intent: OFF
        release.Set();

        secondDone.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
        await Task.Delay(50);

        osSaver.Should().BeFalse();
        lock (writes)
        {
            writes.Should().Equal([true, false]);
        }
    }

    [Fact]
    public void EnergySaverSync_SafeThresholdPlan_NeverInventsHardcodedDefaults_AndDefersWhenBatteryBelowSaved()
    {
        // 1. Missing both saved and Windows default -> leave untouched (null, null), never invent "20"
        var missing = EnergySaverSync.PlanSafeThresholdRestore(null, null, online: false, batteryPercent: 80);
        missing.ApplyDc.Should().BeNull();
        missing.ApplyAc.Should().BeNull();
        missing.KeepPendingDc.Should().BeFalse();

        // 2. Preserves explicit 0 threshold
        var explicitZero = EnergySaverSync.PlanSafeThresholdRestore(0, 0, online: false, batteryPercent: 15);
        explicitZero.ApplyDc.Should().Be(0);
        explicitZero.ApplyAc.Should().Be(0);
        explicitZero.KeepPendingDc.Should().BeFalse();

        // 3. Battery <= saved DC on battery -> defer DC restore (KeepPendingDc = true), restore AC immediately
        var deferred = EnergySaverSync.PlanSafeThresholdRestore(30, 0, online: false, batteryPercent: 25);
        deferred.ApplyDc.Should().BeNull();
        deferred.ApplyAc.Should().Be(0);
        deferred.KeepPendingDc.Should().BeTrue();

        // 4. Online AC or battery > saved DC -> restore DC immediately
        var safeOnline = EnergySaverSync.PlanSafeThresholdRestore(30, 0, online: true, batteryPercent: 25);
        safeOnline.ApplyDc.Should().Be(30);
        safeOnline.KeepPendingDc.Should().BeFalse();
    }

    [Fact]
    public void QuickShareHelper_ResolvesInteractiveLocalAppDataInsteadOfProcessProfile()
    {
        string resolved = QuickShareHelper.ResolveInteractiveLocalAppData(
            s => s.Equals("%LOCALAPPDATA%", StringComparison.OrdinalIgnoreCase)
                ? @"C:\Users\InteractiveUser\AppData\Local"
                : s,
            processFallback: @"C:\Users\ADMIN_Elevated\AppData\Local");

        resolved.Should().Be(@"C:\Users\InteractiveUser\AppData\Local");
    }

    [Fact]
    public void DisplayGeometry_ClampToWorkArea_BringsDisconnectedMonitorPositionOntoVisibleScreen()
    {
        // Monitor was at x=2500 on a disconnected right display; primary screen is 0..1920 x 0..1032
        var (cx, cy) = DisplayGeometry.ClampToWorkArea(2500, 1400, 348, 360, 0, 0, 1920, 1032);
        cx.Should().Be(1920 - 348);
        cy.Should().Be(1032 - 360);

        // Negative left-monitor position when disconnected
        var (nx, ny) = DisplayGeometry.ClampToWorkArea(-800, -120, 348, 360, 0, 0, 1920, 1032);
        nx.Should().Be(0);
        ny.Should().Be(0);

        // Oversized window height clamps cleanly to top-left rather than throwing or drifting negative
        var (ox, oy) = DisplayGeometry.ClampToWorkArea(100, 200, 400, 1200, 0, 0, 1920, 1032);
        ox.Should().Be(100);
        oy.Should().Be(0);
    }

    private sealed class InMemoryRecoveryStore : IEnergySaverRecoveryStore
    {
        private EnergySaverRecoveryState? _state;
        public EnergySaverRecoveryState? Load() => _state;
        public void Save(EnergySaverRecoveryState state) => _state = state;
        public void Clear() => _state = null;
    }
}
