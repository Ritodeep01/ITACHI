using Itachi.Service;
using Xunit;

namespace Itachi.Tests;

public sealed class SafetyTests
{
    static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "itachi-safety-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void KeySafety_Releases_Modifier_And_Esc_Keys()
    {
        var before = KeySafety.ReleaseCount;
        var count = KeySafety.ReleaseHeldKeys();
        Assert.True(count >= 10);
        Assert.True(KeySafety.ReleaseCount > before);
    }

    [Fact]
    public void HumanGuard_Ignores_Synthetic_Input_Grace_Window()
    {
        var dir = TempDir();
        try
        {
            using var k = new Kernel(dir);
            using var scope = k.HumanGuard.BeginRun();
            Assert.True(k.HumanGuard.Active);
            k.HumanGuard.MarkSynthetic();
            // Immediately after synthetic input, must NOT self-pause.
            Assert.False(k.HumanGuard.CheckHumanInterrupt());
            Assert.False(k.HumanGuard.Paused);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void VisualWatcher_Suspends_Completely_In_GameMode()
    {
        var dir = TempDir();
        try
        {
            using var k = new Kernel(dir);
            k.VisualWatcher.SetEnabled(true);
            Assert.True(k.VisualWatcher.Enabled);
            k.GameMode.Set(true, "test game", manual: true);
            Assert.True(k.GameMode.Active);
            Assert.False(k.VisualWatcher.Poll());
            var st = k.VisualWatcher.Status();
            var json = System.Text.Json.JsonSerializer.Serialize(st);
            Assert.Contains("\"suspendedByGameMode\":true", json);
            Assert.Contains("\"captures\":0", json);
            k.GameMode.Set(false, "test done", manual: false);
            k.VisualWatcher.SetEnabled(false);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
