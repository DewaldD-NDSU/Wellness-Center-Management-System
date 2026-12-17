using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public enum PolicyOutcome
    {
        Done,
        NotFound,
        NotAllowed,
        Invalid,
        Conflict
    }

    public readonly record struct PolicyResult(PolicyOutcome Outcome, string Message, int? DocumentId = null)
    {
        public bool Succeeded => Outcome == PolicyOutcome.Done;
    }

    public sealed record PolicyInput(
        int? DocumentId, string DocumentType, string Version, PolicyKind Kind, PolicyAudience Audience,
        string? Summary, string Body, bool RequiredForParticipation, int? ValidMonths, bool RequiresReacceptance,
        string? ChangeSummary);

    // Where a person stands on one document that applies to them.
    public enum WaiverState
    {
        Current,
        Missing,
        // Signed, but the signature has run out.
        Expired,
        // Signed an earlier version that people must sign again.
        NeedsResigning
    }

    public sealed record RequirementStatus(PolicyDocument Document, PolicyConsent? Consent, WaiverState State, DateTime? ExpiresAtUtc)
    {
        public bool IsCurrent => State == WaiverState.Current;

        // Only required documents stop someone from taking part.
        public bool Blocks => Document.RequiredForParticipation && !IsCurrent;
    }

    // One person (the member, or a dependent they are guardian of) and the documents that apply to them.
    public sealed record SubjectStatus(Member Subject, bool IsSelf, bool IsDependent, List<RequirementStatus> Requirements);

    public sealed record ParticipationCheck(bool Allowed, IReadOnlyList<RequirementStatus> Blocking)
    {
        public static readonly ParticipationCheck Clear = new(true, Array.Empty<RequirementStatus>());

        public string Describe() => string.Join(", ", Blocking.Select(b => $"{b.Document.DocumentType} ({PolicyService.StateText(b.State).ToLowerInvariant()})"));
    }

    public sealed record PolicyRow(PolicyDocument Document, int Applicable, int Current);

    public sealed record ConsentRow(PolicyConsent Consent, string SubjectName, string? SignerName, PolicyDocumentStatus? DocumentStatus, bool? SignatureIntact);

    public static class PolicyService
    {
        public const string FacilityWaiver = "Facility Waiver";
        public const string YouthConsent = "Youth Participation Consent";

        public static Task<bool> CanManageAsync(WellnessCenterContext db, int userId) =>
            BillingAccess.IsManagerAsync(db, userId);

        public static bool Applies(PolicyAudience audience, bool isDependent) => audience switch
        {
            PolicyAudience.Adults => !isDependent,
            PolicyAudience.Dependents => isDependent,
            _ => true
        };

        public static string StateText(WaiverState state) => state switch
        {
            WaiverState.Current => "Signed",
            WaiverState.Missing => "Not signed",
            WaiverState.Expired => "Expired",
            _ => "Needs re-signing"
        };

        public static string AudienceName(PolicyAudience audience) => audience switch
        {
            PolicyAudience.Adults => "Adult members",
            PolicyAudience.Dependents => "Dependents (signed by a guardian)",
            _ => "Everyone"
        };

        public static string StatusName(PolicyDocumentStatus status) => status switch
        {
            PolicyDocumentStatus.Draft => "Draft",
            PolicyDocumentStatus.Active => "In effect",
            PolicyDocumentStatus.Superseded => "Replaced",
            _ => "Retired"
        };

        // ---- Who needs what ---------------------------------------------------------------------------------

        private sealed record Evaluation(List<Member> Members, HashSet<int> DependentIds, Dictionary<int, List<RequirementStatus>> ByMember);

        private static WaiverState Evaluate(PolicyDocument document, PolicyConsent? latest, DateTime nowUtc, out DateTime? expiresAt)
        {
            expiresAt = null;
            if (latest?.SignedTimestamp is not DateTime signed)
            {
                return WaiverState.Missing;
            }

            expiresAt = latest.ExpiresAt ?? (document.ValidMonths is int months ? signed.AddMonths(months) : null);

            if (document.ValidSignaturesFrom is DateTime from && signed < from)
            {
                return WaiverState.NeedsResigning;
            }

            return expiresAt is DateTime end && end <= nowUtc ? WaiverState.Expired : WaiverState.Current;
        }

        private static string ConsentKey(int memberId, string documentType) => $"{memberId}|{documentType.ToUpperInvariant()}";

        // Evaluates every document in effect against each person, using their newest signature of that document.
        private static async Task<Evaluation> EvaluateAsync(WellnessCenterContext db, List<int> memberIds)
        {
            var members = await db.Members.AsNoTracking().Where(m => memberIds.Contains(m.UserId)).ToListAsync();
            var dependentIds = await AttendanceService.GetDependentIdsAsync(db, members);

            var documents = await db.PolicyDocuments.AsNoTracking()
                .Where(d => d.Status == PolicyDocumentStatus.Active)
                .OrderBy(d => d.DocumentType)
                .ToListAsync();

            var consents = await db.PolicyConsents.AsNoTracking()
                .Where(c => memberIds.Contains(c.MemberId) && c.SignedTimestamp != null)
                .ToListAsync();

            var latest = consents
                .GroupBy(c => ConsentKey(c.MemberId, c.DocumentType))
                .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.SignedTimestamp).ThenByDescending(c => c.ConsentId).First());

            var now = DateTime.UtcNow;
            var byMember = new Dictionary<int, List<RequirementStatus>>();
            foreach (var member in members)
            {
                var isDependent = dependentIds.Contains(member.UserId);
                var list = new List<RequirementStatus>();
                foreach (var document in documents.Where(d => Applies(d.Audience, isDependent)))
                {
                    latest.TryGetValue(ConsentKey(member.UserId, document.DocumentType), out var consent);
                    var state = Evaluate(document, consent, now, out var expiresAt);
                    list.Add(new RequirementStatus(document, consent, state, expiresAt));
                }

                byMember[member.UserId] = list;
            }

            return new Evaluation(members, dependentIds, byMember);
        }

        // The check behind every restricted activity: registering for a class, joining a waitlist, booking a trainer.
        public static async Task<ParticipationCheck> CheckParticipationAsync(WellnessCenterContext db, int memberId)
        {
            var results = await CheckParticipationAsync(db, new List<int> { memberId });
            return results.GetValueOrDefault(memberId, ParticipationCheck.Clear);
        }

        public static async Task<Dictionary<int, ParticipationCheck>> CheckParticipationAsync(WellnessCenterContext db, List<int> memberIds)
        {
            if (memberIds.Count == 0)
            {
                return new Dictionary<int, ParticipationCheck>();
            }

            var evaluation = await EvaluateAsync(db, memberIds);
            return evaluation.ByMember.ToDictionary(
                kv => kv.Key,
                kv =>
                {
                    var blocking = kv.Value.Where(r => r.Blocks).ToList();
                    return blocking.Count == 0 ? ParticipationCheck.Clear : new ParticipationCheck(false, blocking);
                });
        }

        // The signed-in member and, when they are a household's primary guardian, their dependents.
        public static async Task<List<SubjectStatus>> GetHouseholdStatusAsync(WellnessCenterContext db, int userId)
        {
            var self = await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.UserId == userId);
            if (self is null)
            {
                return new List<SubjectStatus>();
            }

            var ids = new List<int> { userId };
            if (self.LinkedHouseholdId is int householdId
                && await db.Households.AnyAsync(h => h.HouseholdId == householdId && h.PrimaryGuardianId == userId))
            {
                ids.AddRange(await db.Members.AsNoTracking()
                    .Where(m => m.LinkedHouseholdId == householdId && m.UserId != userId)
                    .Select(m => m.UserId)
                    .ToListAsync());
            }

            var evaluation = await EvaluateAsync(db, ids);
            return evaluation.Members
                .OrderBy(m => m.UserId == userId ? 0 : 1).ThenBy(m => m.Name)
                .Select(m => new SubjectStatus(m, m.UserId == userId, evaluation.DependentIds.Contains(m.UserId), evaluation.ByMember[m.UserId]))
                .ToList();
        }

        // ---- Signing ----------------------------------------------------------------------------------------

        // Signs for the member themselves, or for a dependent when the signer is their primary guardian. A new row is
        // always added, so earlier signatures stay on record.
        public static async Task<PolicyResult> SignAsync(
            WellnessCenterContext db, int actingUserId, int subjectId, int documentId, string? typedName, bool agreed)
        {
            var name = (typedName ?? string.Empty).Trim();
            if (!agreed)
            {
                return new PolicyResult(PolicyOutcome.Invalid, "Please confirm that you have read and agree to this document.");
            }

            if (name.Length < 2 || name.Length > 100)
            {
                return new PolicyResult(PolicyOutcome.Invalid, "Type your full name to sign.");
            }

            var document = await db.PolicyDocuments.FirstOrDefaultAsync(d => d.DocumentId == documentId);
            if (document is null)
            {
                return new PolicyResult(PolicyOutcome.NotFound, "That document could not be found.");
            }

            if (!document.IsSignable)
            {
                return new PolicyResult(PolicyOutcome.Invalid, "This version is no longer in effect. Please open the current version.");
            }

            var subject = await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.UserId == subjectId);
            var actor = await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.UserId == actingUserId);
            if (subject is null || actor is null)
            {
                return new PolicyResult(PolicyOutcome.NotAllowed, "Only members and guardians can sign documents.");
            }

            var isDependent = (await AttendanceService.GetDependentIdsAsync(db, new[] { subject })).Contains(subject.UserId);

            // Ownership comes from the database. A dependent can never sign for themselves.
            if ((isDependent && actingUserId == subjectId) || !await ReservationService.CanManageAsync(db, actingUserId, subjectId))
            {
                return new PolicyResult(PolicyOutcome.NotAllowed, "You can only sign for yourself or for dependents in your household.");
            }

            var who = actingUserId == subjectId ? "you" : subject.Name;
            if (!Applies(document.Audience, isDependent))
            {
                return new PolicyResult(PolicyOutcome.Invalid, $"This document does not apply to {who}.");
            }

            var evaluation = await EvaluateAsync(db, new List<int> { subjectId });
            var current = evaluation.ByMember[subjectId].FirstOrDefault(r => r.Document.DocumentId == documentId);
            if (current is { IsCurrent: true })
            {
                return new PolicyResult(PolicyOutcome.Conflict, $"This is already {(document.Kind == PolicyKind.Waiver ? "signed" : "acknowledged")} for {who}.", documentId);
            }

            var signedAt = DateTime.UtcNow;
            db.PolicyConsents.Add(new PolicyConsent
            {
                MemberId = subjectId,
                DocumentType = document.DocumentType,
                Version = document.Version,
                PolicyDocumentId = document.DocumentId,
                SignedByUserId = actingUserId,
                SignatureName = name,
                SignedTimestamp = signedAt,
                ExpiresAt = document.ValidMonths is int months ? signedAt.AddMonths(months) : null,
                DigitalSignatureToken = ComputeToken(document, subjectId, actingUserId, name, signedAt)
            });
            await db.SaveChangesAsync();

            var verb = document.Kind == PolicyKind.Waiver ? "signed" : "acknowledged";
            await NotificationService.QueueAsync(db, actingUserId, NotificationCategory.Policy,
                $"{document.DocumentType} {verb}",
                $"You {verb} {document.DocumentType} (version {document.Version}) for {(actingUserId == subjectId ? "yourself" : subject.Name)}. A copy of the record is kept on your Waivers & Policies page.",
                "/policies");
            await NotificationService.SaveQuietlyAsync(db);

            return new PolicyResult(PolicyOutcome.Done, $"Thank you. {document.DocumentType} was {verb} for {who}.", documentId);
        }

        // Records a consent given elsewhere in the app (sign-up, adding a dependent) and links it to the document version.
        // Added to the context without saving, so it is saved together with the change it belongs to.
        public static async Task<PolicyConsent> RecordConsentAsync(
            WellnessCenterContext db, string documentType, string fallbackVersion, int memberId, int signedById, string signatureName,
            bool useActiveVersion)
        {
            var document = useActiveVersion
                ? await db.PolicyDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentType == documentType && d.Status == PolicyDocumentStatus.Active)
                : null;
            document ??= await db.PolicyDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentType == documentType && d.Version == fallbackVersion);

            var signedAt = DateTime.UtcNow;
            var consent = new PolicyConsent
            {
                MemberId = memberId,
                DocumentType = documentType,
                Version = document?.Version ?? fallbackVersion,
                PolicyDocumentId = document?.DocumentId,
                SignedByUserId = signedById,
                SignatureName = BillingService.Truncate(signatureName, 100),
                SignedTimestamp = signedAt,
                ExpiresAt = document?.ValidMonths is int months ? signedAt.AddMonths(months) : null,
                DigitalSignatureToken = document is null
                    ? $"web-{Guid.NewGuid():N}"
                    : ComputeToken(document, memberId, signedById, signatureName, signedAt)
            };
            db.PolicyConsents.Add(consent);
            return consent;
        }

        // A fingerprint of exactly what was signed, by whom, for whom and when, so a record can be checked later.
        public static string ComputeToken(PolicyDocument document, int subjectId, int signerId, string signatureName, DateTime signedAtUtc)
        {
            var bodyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(document.Body)));
            var text = $"{document.DocumentId}|{document.DocumentType}|{document.Version}|{bodyHash}|{subjectId}|{signerId}|{signatureName.Trim().ToUpperInvariant()}|{signedAtUtc.Ticks}";
            return "esig1-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        }

        private static bool? IsSignatureIntact(PolicyConsent consent, PolicyDocument? document) =>
            document is null || consent.SignedTimestamp is not DateTime signedAt || consent.SignedByUserId is not int signerId || consent.SignatureName is null
                ? null
                : consent.DigitalSignatureToken == ComputeToken(document, consent.MemberId, signerId, consent.SignatureName, signedAt);

        // ---- Reading ----------------------------------------------------------------------------------------

        public static Task<PolicyDocument?> GetDocumentAsync(WellnessCenterContext db, int documentId) =>
            db.PolicyDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == documentId);

        // Members can read documents in effect that apply to them or their dependents, and any version they signed.
        // Managers can read everything and other staff can read what is in effect.
        public static async Task<bool> CanViewAsync(WellnessCenterContext db, int userId, PolicyDocument document)
        {
            if (await CanManageAsync(db, userId))
            {
                return true;
            }

            if (document.Status == PolicyDocumentStatus.Draft)
            {
                return false;
            }

            if (await db.Staff.AnyAsync(s => s.UserId == userId))
            {
                return document.Status == PolicyDocumentStatus.Active;
            }

            var household = await GetHouseholdStatusAsync(db, userId);
            if (document.Status == PolicyDocumentStatus.Active && household.Any(h => Applies(document.Audience, h.IsDependent)))
            {
                return true;
            }

            var ids = household.Select(h => h.Subject.UserId).ToList();
            return await db.PolicyConsents.AnyAsync(c => ids.Contains(c.MemberId) && c.PolicyDocumentId == document.DocumentId);
        }

        // Every document in effect for staff; for a member, those that apply to them or their dependents.
        public static async Task<List<PolicyDocument>> GetLibraryAsync(WellnessCenterContext db, int userId, bool isStaff)
        {
            if (isStaff)
            {
                return await db.PolicyDocuments.AsNoTracking()
                    .Where(d => d.Status == PolicyDocumentStatus.Active)
                    .OrderBy(d => d.DocumentType)
                    .ToListAsync();
            }

            var household = await GetHouseholdStatusAsync(db, userId);
            return household
                .SelectMany(h => h.Requirements.Select(r => r.Document))
                .GroupBy(d => d.DocumentId)
                .Select(g => g.First())
                .OrderBy(d => d.DocumentType)
                .ToList();
        }

        // The signing history for the member and their dependents. Nothing is ever removed from it.
        public static async Task<List<ConsentRow>> GetHistoryAsync(WellnessCenterContext db, int userId)
        {
            var ids = (await GetHouseholdStatusAsync(db, userId)).Select(h => h.Subject.UserId).ToList();
            if (ids.Count == 0)
            {
                return new List<ConsentRow>();
            }

            var consents = await db.PolicyConsents.AsNoTracking()
                .Where(c => ids.Contains(c.MemberId) && c.SignedTimestamp != null)
                .OrderByDescending(c => c.SignedTimestamp)
                .ToListAsync();

            return await ToRowsAsync(db, consents);
        }

        private static async Task<List<ConsentRow>> ToRowsAsync(WellnessCenterContext db, List<PolicyConsent> consents)
        {
            var userIds = consents.Select(c => c.MemberId)
                .Concat(consents.Where(c => c.SignedByUserId != null).Select(c => c.SignedByUserId!.Value))
                .Distinct().ToList();
            var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.UserId)).ToDictionaryAsync(u => u.UserId, u => u.Name);

            var documentIds = consents.Where(c => c.PolicyDocumentId != null).Select(c => c.PolicyDocumentId!.Value).Distinct().ToList();
            var documents = await db.PolicyDocuments.AsNoTracking().Where(d => documentIds.Contains(d.DocumentId)).ToDictionaryAsync(d => d.DocumentId);

            return consents.Select(c =>
            {
                var document = c.PolicyDocumentId is int id ? documents.GetValueOrDefault(id) : null;
                return new ConsentRow(
                    c,
                    names.GetValueOrDefault(c.MemberId, "Unknown"),
                    c.SignedByUserId is int signer ? names.GetValueOrDefault(signer) : null,
                    document?.Status,
                    IsSignatureIntact(c, document));
            }).ToList();
        }

        // ---- Managing documents -----------------------------------------------------------------------------

        // Every version of every document, with how many of the people it applies to have a current signature.
        public static async Task<List<PolicyRow>> GetDocumentsAsync(WellnessCenterContext db)
        {
            var documents = await db.PolicyDocuments.AsNoTracking()
                .OrderBy(d => d.DocumentType).ThenByDescending(d => d.CreatedAt).ThenByDescending(d => d.DocumentId)
                .ToListAsync();

            var memberIds = await db.Members.AsNoTracking()
                .Where(m => m.MembershipStatus != MemberMembershipStatus.Inactive)
                .Select(m => m.UserId)
                .ToListAsync();
            var evaluation = await EvaluateAsync(db, memberIds);

            var applicable = new Dictionary<int, int>();
            var current = new Dictionary<int, int>();
            foreach (var status in evaluation.ByMember.Values.SelectMany(v => v))
            {
                var id = status.Document.DocumentId;
                applicable[id] = applicable.GetValueOrDefault(id) + 1;
                if (status.IsCurrent)
                {
                    current[id] = current.GetValueOrDefault(id) + 1;
                }
            }

            return documents.Select(d => new PolicyRow(d, applicable.GetValueOrDefault(d.DocumentId), current.GetValueOrDefault(d.DocumentId))).ToList();
        }

        // Every recorded signature, newest first, for the managers' audit view.
        public static async Task<List<ConsentRow>> GetConsentLogAsync(WellnessCenterContext db, string? documentType = null, int take = 300)
        {
            var query = db.PolicyConsents.AsNoTracking().Where(c => c.SignedTimestamp != null);
            if (!string.IsNullOrWhiteSpace(documentType))
            {
                query = query.Where(c => c.DocumentType == documentType);
            }

            var consents = await query.OrderByDescending(c => c.SignedTimestamp).Take(take).ToListAsync();
            return await ToRowsAsync(db, consents);
        }

        private static string? Validate(PolicyInput input)
        {
            var type = input.DocumentType?.Trim() ?? string.Empty;
            var version = input.Version?.Trim() ?? string.Empty;
            var body = input.Body?.Trim() ?? string.Empty;

            if (type.Length < 2 || type.Length > 100)
            {
                return "Give the document a name of 2 to 100 characters.";
            }

            if (version.Length < 1 || version.Length > 30)
            {
                return "Give the document a version (for example 1.0).";
            }

            if (body.Length < 20)
            {
                return "The document text is too short.";
            }

            if (body.Length > 20000)
            {
                return "The document text is too long (20,000 characters at most).";
            }

            if (input.Summary is { Length: > 300 })
            {
                return "The summary can be 300 characters at most.";
            }

            if (input.ChangeSummary is { Length: > 500 })
            {
                return "The description of changes can be 500 characters at most.";
            }

            if (input.ValidMonths is < 1 or > 120)
            {
                return "A signature can stay valid for 1 to 120 months, or leave it blank for no expiry.";
            }

            return null;
        }

        private static string? ValidateDocument(PolicyDocument d) => Validate(new PolicyInput(
            d.DocumentId, d.DocumentType, d.Version, d.Kind, d.Audience, d.Summary, d.Body, d.RequiredForParticipation,
            d.ValidMonths, d.RequiresReacceptance, d.ChangeSummary));

        private static readonly PolicyResult NotManager = new(PolicyOutcome.NotAllowed, "Only managers can maintain policy documents.");

        // Creates a draft, or updates an existing one. Published versions can't be edited; revise them into a new draft.
        public static async Task<PolicyResult> SaveDraftAsync(WellnessCenterContext db, int actingUserId, PolicyInput input)
        {
            if (!await CanManageAsync(db, actingUserId))
            {
                return NotManager;
            }

            var error = Validate(input);
            if (error is not null)
            {
                return new PolicyResult(PolicyOutcome.Invalid, error);
            }

            var type = input.DocumentType.Trim();
            var version = input.Version.Trim();

            var existingId = input.DocumentId ?? 0;
            PolicyDocument? document = null;
            if (input.DocumentId is int id)
            {
                document = await db.PolicyDocuments.FirstOrDefaultAsync(d => d.DocumentId == id);
                if (document is null)
                {
                    return new PolicyResult(PolicyOutcome.NotFound, "That document could not be found.");
                }

                if (document.Status != PolicyDocumentStatus.Draft)
                {
                    return new PolicyResult(PolicyOutcome.Invalid, "Only drafts can be edited. Create a new version to make changes.");
                }
            }

            if (await db.PolicyDocuments.AnyAsync(d => d.DocumentId != existingId && d.DocumentType == type && d.Version == version))
            {
                return new PolicyResult(PolicyOutcome.Conflict, $"{type} already has a version {version}. Choose a different version.");
            }

            if (await db.PolicyDocuments.AnyAsync(d => d.DocumentId != existingId && d.DocumentType == type && d.Status == PolicyDocumentStatus.Draft))
            {
                return new PolicyResult(PolicyOutcome.Conflict, $"{type} already has a draft. Edit or delete that one first.");
            }

            if (document is null)
            {
                var name = await db.Users.AsNoTracking().Where(u => u.UserId == actingUserId).Select(u => u.Name).FirstOrDefaultAsync() ?? "Manager";
                document = new PolicyDocument { CreatedById = actingUserId, CreatedByName = name, CreatedAt = DateTime.UtcNow };
                db.PolicyDocuments.Add(document);
            }

            document.DocumentType = type;
            document.Version = version;
            document.Kind = input.Kind;
            document.Audience = input.Audience;
            document.Summary = string.IsNullOrWhiteSpace(input.Summary) ? null : input.Summary.Trim();
            document.Body = input.Body.Trim();
            document.RequiredForParticipation = input.RequiredForParticipation;
            document.ValidMonths = input.ValidMonths;
            document.RequiresReacceptance = input.RequiresReacceptance;
            document.ChangeSummary = string.IsNullOrWhiteSpace(input.ChangeSummary) ? null : input.ChangeSummary.Trim();

            await db.SaveChangesAsync();
            return new PolicyResult(PolicyOutcome.Done, $"Draft of {type} {version} saved. It is not visible to members until you publish it.", document.DocumentId);
        }

        public static async Task<PolicyResult> DeleteDraftAsync(WellnessCenterContext db, int actingUserId, int documentId)
        {
            if (!await CanManageAsync(db, actingUserId))
            {
                return NotManager;
            }

            var document = await db.PolicyDocuments.FirstOrDefaultAsync(d => d.DocumentId == documentId);
            if (document is null)
            {
                return new PolicyResult(PolicyOutcome.NotFound, "That document could not be found.");
            }

            // Published versions are part of the record and are never deleted.
            if (document.Status != PolicyDocumentStatus.Draft)
            {
                return new PolicyResult(PolicyOutcome.Invalid, "Only drafts can be deleted. Published versions are kept for the record.");
            }

            db.PolicyDocuments.Remove(document);
            await db.SaveChangesAsync();
            return new PolicyResult(PolicyOutcome.Done, $"The draft of {document.DocumentType} {document.Version} was deleted.");
        }

        // Starts a draft of the next version from an existing one.
        public static async Task<PolicyResult> CreateRevisionAsync(WellnessCenterContext db, int actingUserId, int fromDocumentId)
        {
            if (!await CanManageAsync(db, actingUserId))
            {
                return NotManager;
            }

            var source = await db.PolicyDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == fromDocumentId);
            if (source is null)
            {
                return new PolicyResult(PolicyOutcome.NotFound, "That document could not be found.");
            }

            var draft = await db.PolicyDocuments.AsNoTracking()
                .FirstOrDefaultAsync(d => d.DocumentType == source.DocumentType && d.Status == PolicyDocumentStatus.Draft);
            if (draft is not null)
            {
                return new PolicyResult(PolicyOutcome.Conflict, $"{source.DocumentType} already has a draft (version {draft.Version}).", draft.DocumentId);
            }

            var version = NextVersion(source.Version);
            while (await db.PolicyDocuments.AnyAsync(d => d.DocumentType == source.DocumentType && d.Version == version))
            {
                version = NextVersion(version);
            }

            var name = await db.Users.AsNoTracking().Where(u => u.UserId == actingUserId).Select(u => u.Name).FirstOrDefaultAsync() ?? "Manager";
            var revision = new PolicyDocument
            {
                DocumentType = source.DocumentType,
                Version = version,
                Kind = source.Kind,
                Audience = source.Audience,
                Summary = source.Summary,
                Body = source.Body,
                RequiredForParticipation = source.RequiredForParticipation,
                ValidMonths = source.ValidMonths,
                RequiresReacceptance = true,
                Status = PolicyDocumentStatus.Draft,
                CreatedAt = DateTime.UtcNow,
                CreatedById = actingUserId,
                CreatedByName = name
            };
            db.PolicyDocuments.Add(revision);
            await db.SaveChangesAsync();

            return new PolicyResult(PolicyOutcome.Done, $"A draft of {revision.DocumentType} {revision.Version} was created from version {source.Version}.", revision.DocumentId);
        }

        internal static string NextVersion(string version)
        {
            var parts = version.Split('.');
            if (parts.Length >= 2 && int.TryParse(parts[^1], out var last))
            {
                parts[^1] = (last + 1).ToString();
                return string.Join('.', parts);
            }

            return version + ".1";
        }

        // Puts a draft in effect and replaces the version that was in effect before it. Optionally tells the people it affects.
        public static async Task<PolicyResult> PublishAsync(WellnessCenterContext db, int actingUserId, int documentId, bool notifyMembers)
        {
            if (!await CanManageAsync(db, actingUserId))
            {
                return NotManager;
            }

            await using var transaction = await db.Database.BeginTransactionAsync();

            var document = await db.PolicyDocuments.FirstOrDefaultAsync(d => d.DocumentId == documentId);
            if (document is null)
            {
                return new PolicyResult(PolicyOutcome.NotFound, "That document could not be found.");
            }

            if (document.Status != PolicyDocumentStatus.Draft)
            {
                return new PolicyResult(PolicyOutcome.Invalid, "Only drafts can be published.");
            }

            var error = ValidateDocument(document);
            if (error is not null)
            {
                return new PolicyResult(PolicyOutcome.Invalid, error);
            }

            var now = DateTime.UtcNow;
            var name = await db.Users.AsNoTracking().Where(u => u.UserId == actingUserId).Select(u => u.Name).FirstOrDefaultAsync() ?? "Manager";

            var previous = await db.PolicyDocuments
                .FirstOrDefaultAsync(d => d.DocumentType == document.DocumentType && d.Status == PolicyDocumentStatus.Active);
            if (previous is not null)
            {
                previous.Status = PolicyDocumentStatus.Superseded;
                previous.EndedAt = now;
                previous.SupersededByDocumentId = document.DocumentId;
            }

            // Without re-acceptance, signatures of the version being replaced keep counting.
            document.ValidSignaturesFrom = previous is not null && !document.RequiresReacceptance ? previous.ValidSignaturesFrom : now;
            document.Status = PolicyDocumentStatus.Active;
            document.PublishedAt = now;
            document.PublishedById = actingUserId;
            document.PublishedByName = name;

            await db.SaveChangesAsync();

            var notified = 0;
            if (notifyMembers)
            {
                notified = await NotifyAffectedAsync(db, document);
                await NotificationService.SaveQuietlyAsync(db);
            }

            await transaction.CommitAsync();

            var message = $"{document.DocumentType} {document.Version} is now in effect"
                + (previous is not null ? $" and replaces version {previous.Version}" : string.Empty)
                + (notified > 0 ? $". {notified} people were notified." : ".");
            return new PolicyResult(PolicyOutcome.Done, message, document.DocumentId);
        }

        // Adults for adult documents, and the guardians of dependents for dependent documents.
        private static async Task<int> NotifyAffectedAsync(WellnessCenterContext db, PolicyDocument document)
        {
            var members = await db.Members.AsNoTracking()
                .Where(m => m.MembershipStatus != MemberMembershipStatus.Inactive)
                .ToListAsync();
            var dependentIds = await AttendanceService.GetDependentIdsAsync(db, members);

            var recipients = new HashSet<int>();
            if (document.Audience is PolicyAudience.Adults or PolicyAudience.Everyone)
            {
                recipients.UnionWith(members.Where(m => !dependentIds.Contains(m.UserId)).Select(m => m.UserId));
            }

            if (document.Audience is PolicyAudience.Dependents or PolicyAudience.Everyone)
            {
                var householdIds = members.Where(m => dependentIds.Contains(m.UserId)).Select(m => m.LinkedHouseholdId!.Value).Distinct().ToList();
                recipients.UnionWith(await db.Households.AsNoTracking()
                    .Where(h => householdIds.Contains(h.HouseholdId))
                    .Select(h => h.PrimaryGuardianId)
                    .ToListAsync());
            }

            var action = document.Kind == PolicyKind.Waiver ? "sign" : "review and acknowledge";
            var body = document.RequiredForParticipation
                ? $"{document.DocumentType} (version {document.Version}) is now in effect. Please {action} it before you register for classes or book appointments."
                : $"{document.DocumentType} (version {document.Version}) is now in effect. Please {action} it.";
            if (!string.IsNullOrWhiteSpace(document.ChangeSummary))
            {
                body += $" What changed: {document.ChangeSummary}";
            }

            var count = 0;
            foreach (var userId in recipients)
            {
                var queued = await NotificationService.QueueAsync(db, userId, NotificationCategory.Policy,
                    $"New {document.KindName.ToLowerInvariant()}: {document.DocumentType}", body, $"/policies/{document.DocumentId}", $"policy-{document.DocumentId}");
                if (queued is not null)
                {
                    count++;
                }
            }

            return count;
        }

        // Withdraws a document in effect without replacing it. Signatures already given stay on record.
        public static async Task<PolicyResult> RetireAsync(WellnessCenterContext db, int actingUserId, int documentId, string? reason)
        {
            if (!await CanManageAsync(db, actingUserId))
            {
                return NotManager;
            }

            var why = reason?.Trim() ?? string.Empty;
            if (why.Length < 3)
            {
                return new PolicyResult(PolicyOutcome.Invalid, "Please give a reason for retiring this document.");
            }

            var document = await db.PolicyDocuments.FirstOrDefaultAsync(d => d.DocumentId == documentId);
            if (document is null)
            {
                return new PolicyResult(PolicyOutcome.NotFound, "That document could not be found.");
            }

            if (document.Status != PolicyDocumentStatus.Active)
            {
                return new PolicyResult(PolicyOutcome.Invalid, "Only a document that is in effect can be retired.");
            }

            document.Status = PolicyDocumentStatus.Retired;
            document.EndedAt = DateTime.UtcNow;
            document.RetiredReason = BillingService.Truncate(why, 300);
            await db.SaveChangesAsync();

            return new PolicyResult(PolicyOutcome.Done, $"{document.DocumentType} {document.Version} was retired. It no longer applies to anyone, and its signatures stay on record.", documentId);
        }
    }
}
