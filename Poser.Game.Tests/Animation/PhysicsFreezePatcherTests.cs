using Dalamud.Game;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using NSubstitute;
using Poser.Game.Animation;

namespace Poser.Game.Tests.Animation;

public sealed class PhysicsFreezePatcherTests
{
    private static readonly byte[] Original = [0x0F, 0x11, 0x77, 0, 0, 0, 0, 0, 0, 0x0F, 0x11, 0x48, 0x10];
    private static readonly byte[] Frozen = [0x90, 0x90, 0x90, 0, 0, 0, 0, 0, 0, 0x90, 0x90, 0x90, 0x90];

    [Fact]
    public void Interrupted_physics_changes_restore_both_instructions_and_page_permissions()
    {
        // Fail before and after each permission change and write, in both directions.
        foreach (bool freeze in new[] { true, false })
        for (int step = 1; step <= 12; ++step)
        {
            var memory = new PatchMemory();
            using var patch = new PhysicsFreezePatcher(Substitute.For<ISigScanner>(), Substitute.For<IPluginLog>(), memory);
            Assert.True(patch.SetFrozen(!freeze).Success);
            memory.Fault = step;
            Assert.False(patch.SetFrozen(freeze).Success);
            Assert.Equal(!freeze, patch.IsFrozen);
            Assert.Equal(freeze ? Original : Frozen, memory.Bytes);
            Assert.Equal(MemoryProtection.ExecuteRead, memory.Protection);
            Assert.True(patch.SetFrozen(freeze).Success);
            Assert.Equal(freeze ? Frozen : Original, memory.Bytes);
            patch.Dispose();
            Assert.Equal(Original, memory.Bytes);
        }
    }

    [Fact]
    public void Recovery_retries_only_owned_writes_and_leaves_foreign_changes_alone()
    {
        var memory = new PatchMemory { Fault = 9, Persist = true };
        using var patch = new PhysicsFreezePatcher(Substitute.For<ISigScanner>(), Substitute.For<IPluginLog>(), memory);
        Assert.False(patch.SetFrozen(true).Success);
        Assert.False(patch.SetFrozen(false).Success);
        memory.Persist = false;
        memory.Fault = 0;
        memory.Bytes[0] = 0x40;
        Assert.False(patch.SetFrozen(false).Success);
        Assert.Equal(0x40, memory.Bytes[0]);
        Assert.Equal(Original[9..], memory.Bytes[9..]);
        memory.Bytes[0] = Original[0];
        patch.Dispose();
        Assert.Equal(Original, memory.Bytes);
    }

    private sealed class PatchMemory : IPhysicsPatchNative
    {
        public readonly byte[] Bytes = [.. Original];
        public MemoryProtection Protection = MemoryProtection.ExecuteRead;
        public int Fault;
        public bool Persist;

        private void Step()
        {
            if (Fault > 0 && --Fault == 0)
            {
                if (Persist) Fault = 1;
                throw new InvalidOperationException();
            }
        }

        public bool TryScanFreezeSite(ISigScanner scanner, out nint address) { address = 9; return true; }
        public byte[] ReadRaw(nint address, int length) => Bytes.AsSpan((int)address, length).ToArray();

        public void WriteRaw(nint address, byte[] data)
        {
            Step();
            data.CopyTo(Bytes, (int)address);
            Step();
        }

        public void ChangePermission(nint address, int length, MemoryProtection protection, out MemoryProtection? previous)
        {
            Step();
            previous = Protection;
            Protection = protection;
            Step();
        }
    }
}
