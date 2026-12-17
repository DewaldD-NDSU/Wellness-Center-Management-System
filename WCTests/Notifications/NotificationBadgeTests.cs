using Wellness_Center_Management_System.Services;

namespace WCTests.Notifications;

[TestClass]
public sealed class NotificationBadgeTests
{
    [TestMethod]
    public void Notify_WithoutSubscribers_DoesNothing()
    {
        new NotificationBadge().Notify();
    }

    [TestMethod]
    public void Notify_RaisesChangedForEverySubscriber()
    {
        var badge = new NotificationBadge();
        int first = 0, second = 0;
        badge.Changed += () => first++;
        badge.Changed += () => second++;

        badge.Notify();
        badge.Notify();

        Assert.AreEqual(2, first);
        Assert.AreEqual(2, second);
    }

    [TestMethod]
    public void Notify_AfterUnsubscribing_NoLongerCallsTheHandler()
    {
        var badge = new NotificationBadge();
        var calls = 0;
        void Handler() => calls++;
        badge.Changed += Handler;
        badge.Notify();

        badge.Changed -= Handler;
        badge.Notify();

        Assert.AreEqual(1, calls);
    }
}
