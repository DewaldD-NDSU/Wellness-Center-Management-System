using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;

namespace WCTests.Policies;

[TestClass]
public sealed class PolicyModelTests
{
    // ---- PolicyDocument ------------------------------------------------------------------------------------

    [TestMethod]
    public void PolicyDocument_NewDocumentIsAnAdultWaiverDraft()
    {
        var doc = new PolicyDocument();

        Assert.AreEqual(PolicyKind.Waiver, doc.Kind);
        Assert.AreEqual(PolicyAudience.Adults, doc.Audience);
        Assert.AreEqual(PolicyDocumentStatus.Draft, doc.Status);
        Assert.IsTrue(doc.RequiresReacceptance);
        Assert.IsFalse(doc.RequiredForParticipation);
        Assert.IsNull(doc.ValidMonths);
        Assert.IsFalse(doc.IsSignable);
    }

    [TestMethod]
    [DataRow(PolicyDocumentStatus.Draft, false)]
    [DataRow(PolicyDocumentStatus.Active, true)]
    [DataRow(PolicyDocumentStatus.Superseded, false)]
    [DataRow(PolicyDocumentStatus.Retired, false)]
    public void PolicyDocument_IsSignableOnlyWhenActive(PolicyDocumentStatus status, bool expected)
    {
        Assert.AreEqual(expected, new PolicyDocument { Status = status }.IsSignable);
    }

    [TestMethod]
    [DataRow(PolicyKind.Waiver, "Waiver", "Sign")]
    [DataRow(PolicyKind.Policy, "Policy", "Acknowledge")]
    public void PolicyDocument_KindNameAndActionName(PolicyKind kind, string kindName, string action)
    {
        var doc = new PolicyDocument { Kind = kind };

        Assert.AreEqual(kindName, doc.KindName);
        Assert.AreEqual(action, doc.ActionName);
    }

    // ---- PolicyConsent -------------------------------------------------------------------------------------

    [TestMethod]
    public void PolicyConsent_UnsignedIsNotAConsent()
    {
        Assert.IsFalse(new PolicyConsent().VerifyConsent());
    }

    [TestMethod]
    public void PolicyConsent_RecordSignatureStampsEverything()
    {
        var consent = new PolicyConsent();
        var when = new DateTime(2030, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var expires = when.AddYears(1);

        consent.RecordSignature(7, "Pat Member", "token-1", when, expires);

        Assert.AreEqual(7, consent.SignedByUserId);
        Assert.AreEqual("Pat Member", consent.SignatureName);
        Assert.AreEqual("token-1", consent.DigitalSignatureToken);
        Assert.AreEqual(when, consent.SignedTimestamp);
        Assert.AreEqual(expires, consent.ExpiresAt);
        Assert.IsTrue(consent.VerifyConsent());
    }

    [TestMethod]
    public void PolicyConsent_RecordSignatureWithoutExpiryNeverExpires()
    {
        var consent = new PolicyConsent();

        consent.RecordSignature(1, "Pat", "t", DateTime.UtcNow, null);

        Assert.IsNull(consent.ExpiresAt);
    }

    [TestMethod]
    public void PolicyConsent_GetActiveWaiverOfEmptyHistoryIsNull()
    {
        var probe = new PolicyConsent { MemberId = 1, DocumentType = "Waiver" };

        Assert.IsNull(probe.GetActiveWaiver(Array.Empty<PolicyConsent>()));
    }

    [TestMethod]
    public void PolicyConsent_GetActiveWaiverReturnsTheNewestSignatureOfThatPersonAndDocument()
    {
        var now = DateTime.UtcNow;
        var oldest = Signed(1, 1, "Waiver", now.AddDays(-10));
        var newest = Signed(2, 1, "waiver", now.AddDays(-1));
        var otherPerson = Signed(3, 2, "Waiver", now);
        var otherDocument = Signed(4, 1, "Conduct", now);
        var blank = new PolicyConsent { ConsentId = 5, MemberId = 1, DocumentType = "Waiver" };
        var probe = new PolicyConsent { MemberId = 1, DocumentType = "WAIVER" };

        var active = probe.GetActiveWaiver(new[] { oldest, newest, otherPerson, otherDocument, blank });

        Assert.AreSame(newest, active);
    }

    [TestMethod]
    public void PolicyConsent_GetActiveWaiverBreaksTiesWithTheHigherConsentId()
    {
        var when = DateTime.UtcNow;
        var first = Signed(10, 1, "Waiver", when);
        var second = Signed(11, 1, "Waiver", when);
        var probe = new PolicyConsent { MemberId = 1, DocumentType = "Waiver" };

        Assert.AreSame(second, probe.GetActiveWaiver(new[] { first, second }));
        Assert.AreSame(second, probe.GetActiveWaiver(new[] { second, first }));
    }

    [TestMethod]
    public void PolicyConsent_GetActiveWaiverIgnoresUnsignedRecords()
    {
        var blank = new PolicyConsent { ConsentId = 1, MemberId = 1, DocumentType = "Waiver" };
        var probe = new PolicyConsent { MemberId = 1, DocumentType = "Waiver" };

        Assert.IsNull(probe.GetActiveWaiver(new[] { blank }));
    }

    private static PolicyConsent Signed(int consentId, int memberId, string type, DateTime signedAt) =>
        new() { ConsentId = consentId, MemberId = memberId, DocumentType = type, SignedTimestamp = signedAt };

    // ---- ServiceCatalog ------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow(0, 99, "All ages")]
    [DataRow(-1, 120, "All ages")]
    [DataRow(13, 99, "Ages 13 and higher")]
    [DataRow(18, 150, "Ages 18 and higher")]
    [DataRow(0, 12, "Ages 12 and under")]
    [DataRow(-3, 5, "Ages 5 and under")]
    [DataRow(7, 7, "Age 7")]
    [DataRow(5, 12, "Ages 5\u201312")]
    public void ServiceCatalog_DescribeAges(int min, int max, string expected)
    {
        Assert.AreEqual(expected, ServiceCatalog.DescribeAges(min, max));
    }

    [TestMethod]
    [DataRow(0, "Any membership")]
    [DataRow(-2, "Any membership")]
    [DataRow(1, "Tier 1 or higher")]
    [DataRow(3, "Tier 3 or higher")]
    public void ServiceCatalog_DescribeTier(int tier, string expected)
    {
        Assert.AreEqual(expected, ServiceCatalog.DescribeTier(tier));
    }

    [TestMethod]
    [DataRow(0, 17, true)]
    [DataRow(5, 12, true)]
    [DataRow(13, 17, true)]
    [DataRow(0, 18, false)]
    [DataRow(18, 99, false)]
    public void ServiceCatalog_IsYouthProgramWhenUpperAgeIsBelowAdulthood(int min, int max, bool expected)
    {
        Assert.AreEqual(expected, new ServiceCatalog { AgeMin = min, AgeMax = max }.IsYouthProgram);
    }

    [TestMethod]
    public void ServiceCatalog_TextPropertiesUseTheDescribers()
    {
        var service = new ServiceCatalog { AgeMin = 13, AgeMax = 99, PrerequisiteTier = 2 };

        Assert.AreEqual("Ages 13 and higher", service.AgeRangeText);
        Assert.AreEqual("Tier 2 or higher", service.TierText);
    }

    [TestMethod]
    public void ServiceCatalog_AddServiceFillsTheDetailsButNotAvailability()
    {
        var service = new ServiceCatalog { IsAvailable = false };

        service.AddService("Yoga", "A calm class", 12.5m, 16, 80, 2);

        Assert.AreEqual("Yoga", service.ServiceName);
        Assert.AreEqual("A calm class", service.Description);
        Assert.AreEqual(12.5m, service.Price);
        Assert.AreEqual(16, service.AgeMin);
        Assert.AreEqual(80, service.AgeMax);
        Assert.AreEqual(2, service.PrerequisiteTier);
        Assert.IsFalse(service.IsAvailable);
    }

    [TestMethod]
    public void ServiceCatalog_NewServiceIsAvailable()
    {
        Assert.IsTrue(new ServiceCatalog().IsAvailable);
    }

    [TestMethod]
    [DataRow(true, 16, 2, true)]
    [DataRow(true, 15, 2, false)]
    [DataRow(true, 16, 1, false)]
    [DataRow(true, 80, 5, true)]
    [DataRow(true, 81, 5, false)]
    [DataRow(false, 30, 5, false)]
    public void ServiceCatalog_FilterByEligibilityChecksAvailabilityAgeAndTier(bool available, int age, int tier, bool expected)
    {
        var service = new ServiceCatalog { IsAvailable = available, AgeMin = 16, AgeMax = 80, PrerequisiteTier = 2 };

        Assert.AreEqual(expected, service.FilterByEligibility(age, tier));
    }

    [TestMethod]
    public void ServiceCatalog_ToggleAvailabilityFlipsEachTime()
    {
        var service = new ServiceCatalog();

        service.ToggleAvailability();
        Assert.IsFalse(service.IsAvailable);

        service.ToggleAvailability();
        Assert.IsTrue(service.IsAvailable);
    }

    [TestMethod]
    public void ServiceCatalog_AgeConstants()
    {
        Assert.AreEqual(18, ServiceCatalog.AdultAge);
        Assert.AreEqual(99, ServiceCatalog.NoAgeLimit);
    }

    // ---- SeedPolicyTexts and well-known names --------------------------------------------------------------

    [TestMethod]
    public void SeedPolicyTexts_EachTextIsASampleOfUsableLength()
    {
        var texts = new Dictionary<string, string>
        {
            [nameof(SeedPolicyTexts.TermsOfService)] = SeedPolicyTexts.TermsOfService,
            [nameof(SeedPolicyTexts.FacilityWaiver)] = SeedPolicyTexts.FacilityWaiver,
            [nameof(SeedPolicyTexts.YouthConsent)] = SeedPolicyTexts.YouthConsent,
            [nameof(SeedPolicyTexts.PersonalTrainingAgreement)] = SeedPolicyTexts.PersonalTrainingAgreement,
            [nameof(SeedPolicyTexts.CodeOfConduct)] = SeedPolicyTexts.CodeOfConduct,
            [nameof(SeedPolicyTexts.CancellationPolicy)] = SeedPolicyTexts.CancellationPolicy
        };

        foreach (var (name, text) in texts)
        {
            StringAssert.StartsWith(text, "Sample ", name);
            StringAssert.Contains(text, "for demonstration only", name);
            Assert.IsTrue(text.Trim().Length is >= 20 and <= 20000, name);
        }

        Assert.AreEqual(texts.Count, texts.Values.Distinct().Count());
    }

    [TestMethod]
    public void SeedPolicyTexts_SignedDocumentsExplainTypedNameSignature()
    {
        StringAssert.Contains(SeedPolicyTexts.FacilityWaiver, "typing my full name");
        StringAssert.Contains(SeedPolicyTexts.YouthConsent, "typing my full name");
        StringAssert.Contains(SeedPolicyTexts.YouthConsent, "PARENT OR GUARDIAN");
    }

    [TestMethod]
    public void PolicyService_WellKnownDocumentNames()
    {
        Assert.AreEqual("Facility Waiver", PolicyService.FacilityWaiver);
        Assert.AreEqual("Youth Participation Consent", PolicyService.YouthConsent);
    }
}
