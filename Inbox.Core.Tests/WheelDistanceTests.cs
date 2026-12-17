using Inbox.UI.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Inbox.Core.Tests;

[TestClass]
public sealed class WheelDistanceTests
{
    [TestMethod]
    [DataRow(-120, 3u, 120)]
    [DataRow(120, 3u, -120)]
    [DataRow(-30, 3u, 30)]
    [DataRow(-240, 3u, 240)]
    [DataRow(-120, 1u, 40)]
    [DataRow(-120, 0u, 0)]
    [DataRow(-120, uint.MaxValue, 500)]
    [DataRow(-120, 30u, 500)]
    public void PreservesWheelDirectionAndWindowsPreferences(int delta, uint lines, int expected) =>
        Assert.AreEqual((double)expected, WheelDistance.Calculate(delta, lines, 500));
}
