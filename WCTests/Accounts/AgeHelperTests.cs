using Wellness_Center_Management_System.Services;

namespace WCTests.Accounts;

[TestClass]
public sealed class AgeHelperTests
{
    [TestMethod]
    public void HasDateOfBirth_MinValueAndOldPlaceholders_AreMissing()
    {
        Assert.IsFalse(AgeHelper.HasDateOfBirth(DateTime.MinValue));
        Assert.IsFalse(AgeHelper.HasDateOfBirth(new DateTime(1900, 12, 31)));
    }

    [TestMethod]
    public void HasDateOfBirth_FirstDayOf1901AndLater_IsPresent()
    {
        Assert.IsTrue(AgeHelper.HasDateOfBirth(new DateTime(1901, 1, 1)));
        Assert.IsTrue(AgeHelper.HasDateOfBirth(new DateTime(1990, 6, 15)));
        Assert.IsTrue(AgeHelper.HasDateOfBirth(DateTime.Today));
    }

    [TestMethod]
    public void CalculateAge_BirthdayIsToday_CountsTheFullYear()
    {
        Assert.AreEqual(30, AgeHelper.CalculateAge(DateTime.Today.AddYears(-30)));
    }

    [TestMethod]
    public void CalculateAge_BirthdayIsTomorrow_IsStillOneYearYounger()
    {
        Assert.AreEqual(29, AgeHelper.CalculateAge(DateTime.Today.AddYears(-30).AddDays(1)));
    }

    [TestMethod]
    public void CalculateAge_BirthdayWasYesterday_CountsTheFullYear()
    {
        Assert.AreEqual(30, AgeHelper.CalculateAge(DateTime.Today.AddYears(-30).AddDays(-1)));
    }

    [TestMethod]
    public void CalculateAge_BornToday_IsZero()
    {
        Assert.AreEqual(0, AgeHelper.CalculateAge(DateTime.Today));
    }

    [TestMethod]
    public void CalculateAge_TimeOfDayIsIgnored()
    {
        Assert.AreEqual(30, AgeHelper.CalculateAge(DateTime.Today.AddYears(-30).AddHours(23)));
    }

    [TestMethod]
    public void CalculateAge_FutureBirthDate_IsNegative()
    {
        Assert.IsTrue(AgeHelper.CalculateAge(DateTime.Today.AddDays(1)) < 0);
    }

    [TestMethod]
    public void CalculateAge_LeapDayBirthday_TurnsAYearOlderOnMarchFirstInCommonYears()
    {
        var today = DateTime.Today;
        var beforeBirthday = today.Month < 3 && !(today.Month == 2 && today.Day == 29);

        Assert.AreEqual(today.Year - 2000 - (beforeBirthday ? 1 : 0), AgeHelper.CalculateAge(new DateTime(2000, 2, 29)));
    }
}
