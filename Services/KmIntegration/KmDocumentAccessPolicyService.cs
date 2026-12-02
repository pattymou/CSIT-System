using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SIT.DepartmentSystem.Web.Data;
using SIT.DepartmentSystem.Web.Entities;

namespace SIT.DepartmentSystem.Web.Services.KmIntegration;

public sealed record KmResolvedDocumentAccessPolicy(
    KmDocumentAccessPolicy Policy,
    string? FileName,
    string? EquipmentId,
    Guid? AlternateDocumentId);

public sealed class KmDocumentAccessPolicyService(
    IDbContextFactory<AppDbContext> dbFactory,
    TimeProvider? clock = null)
{
    private const int MaxGrantEntries = 20;
    private const int MaxGrantValueLength = 100;
    private const int MaxStoredDetailsLength = 1000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    public async Task<KmResolvedDocumentAccessPolicy?> ResolveAsync(
        Guid documentId,
        int? version = null,
        string? sourceType = null,
        CancellationToken cancellationToken = default)
    {
        if (documentId == Guid.Empty) return null;
        if (version.HasValue && version.Value < 1)
            throw new ArgumentException("Version must be >= 1.", nameof(version));
        if (!string.IsNullOrWhiteSpace(sourceType) && !KmAnalysisSourceTypes.All.Contains(sourceType))
            throw new ArgumentException("Unknown sourceType.", nameof(sourceType));

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await ResolveCoreAsync(db, documentId, version, sourceType, cancellationToken);
    }

    internal static async Task<KmDocumentAccessPolicy?> ResolveForDbAsync(
        AppDbContext db,
        Guid documentId,
        int? version,
        string sourceType,
        CancellationToken cancellationToken = default)
    {
        var resolved = await ResolveCoreAsync(db, documentId, version, sourceType, cancellationToken);
        return resolved?.Policy;
    }

    public async Task<KmDocumentAccessPolicyMutationResult> UpdatePolicyAsync(
        ClaimsPrincipal actor,
        Guid documentId,
        KmDocumentAccessPolicyUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (documentId == Guid.Empty)
            throw new ArgumentException("DocumentId is required.", nameof(documentId));
        var actorAccount = RequireActorAccount(actor);
        var scope = request.AccessScope?.Trim();
        if (string.IsNullOrWhiteSpace(scope) || !KmDocumentAccessScopes.Assignable.Contains(scope))
            throw new ArgumentException("AccessScope must be SharedTechnical, DepartmentExclusive, or CsitInternal.",
                nameof(request));
        if (!string.IsNullOrWhiteSpace(request.SourceType) &&
            !KmAnalysisSourceTypes.All.Contains(request.SourceType))
            throw new ArgumentException("Unknown sourceType.", nameof(request));

        var owningDepartment = NormalizeDepartment(request.OwningDepartment);
        var allowedDepartments = NormalizeGrantList(request.AllowedDepartments, "allowedDepartments");
        var allowedAccounts = NormalizeGrantList(request.AllowedAccounts, "allowedAccounts", lowerCase: true);
        var reason = CleanOptional(request.Reason, 500);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;

        var current = await ResolveCoreAsync(db, documentId, version: null, request.SourceType, cancellationToken)
            ?? throw new KeyNotFoundException("Document was not found.");
        var canonicalDocumentId = current.Policy.DocumentId;
        var sourceType = current.Policy.SourceType;

        if (sourceType == KmAnalysisSourceTypes.TestReport)
        {
            if (scope != KmDocumentAccessScopes.DepartmentExclusive)
                throw new InvalidOperationException(
                    "Test reports must remain DepartmentExclusive and cannot be granted SharedTechnical or CsitInternal scope.");
            if (allowedDepartments.Count > 0 || allowedAccounts.Count > 0)
                throw new InvalidOperationException(
                    "Test reports cannot be granted cross-department or account-level bypass grants.");
            if (string.IsNullOrWhiteSpace(current.Policy.OwningDepartment))
                throw new InvalidOperationException(
                    "TestReport owningDepartment must originate from the source business record and cannot be assigned via ACL override.");
            if (!string.IsNullOrWhiteSpace(owningDepartment) &&
                !string.Equals(owningDepartment, current.Policy.OwningDepartment, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "TestReport owningDepartment must originate from the source business record and cannot be transferred via ACL override.");
            owningDepartment = current.Policy.OwningDepartment;
        }

        if (scope == KmDocumentAccessScopes.SharedTechnical)
        {
            if (sourceType is KmAnalysisSourceTypes.TestReport or
                KmAnalysisSourceTypes.VerificationApplicationAttachment)
                throw new InvalidOperationException(
                    "Test reports and verification application attachments cannot be granted SharedTechnical scope.");
            if (!request.SharedTechnicalApproved)
                throw new ArgumentException(
                    "SharedTechnical scope requires explicit sharedTechnicalApproved=true.", nameof(request));
        }
        else if (request.SharedTechnicalApproved)
        {
            throw new ArgumentException(
                "sharedTechnicalApproved can only be true when accessScope is SharedTechnical.", nameof(request));
        }

        if (scope == KmDocumentAccessScopes.DepartmentExclusive)
        {
            owningDepartment ??= current.Policy.OwningDepartment;
            if (string.IsNullOrWhiteSpace(owningDepartment))
                throw new ArgumentException(
                    "DepartmentExclusive scope requires an authoritative owningDepartment.", nameof(request));
        }
        else if (scope == KmDocumentAccessScopes.CsitInternal)
        {
            if (allowedDepartments.Count > 0 || allowedAccounts.Count > 0)
                throw new InvalidOperationException(
                    "CsitInternal documents cannot carry additional department or account grants; classify explicitly as SharedTechnical if sharing is approved.");
            owningDepartment ??= KmDocumentAccessPolicySchema.CsitInternalDepartment;
        }

        var now = UtcNow();
        var nextVersion = await NextPermissionVersionAsync(db, canonicalDocumentId, sourceType, cancellationToken);
        var stored = new StoredAccessPolicy(
            scope,
            owningDepartment,
            scope == KmDocumentAccessScopes.SharedTechnical && request.SharedTechnicalApproved,
            allowedDepartments,
            allowedAccounts,
            IsRevoked: false,
            RevokedAt: null);
        var details = SerializeStoredPolicy(stored);

        db.ApprovalAuditEvents.Add(ApprovalAuditEvent.Create(
            submissionId: canonicalDocumentId,
            menuCode: sourceType,
            moduleCode: KmDocumentAccessPolicySchema.AuditModuleCode,
            action: ApprovalAuditActions.DocumentAccessPolicyUpdated,
            actor: actorAccount,
            when: now,
            from: null,
            to: null,
            reason: reason,
            attempt: nextVersion,
            details: details));
        await db.SaveChangesAsync(cancellationToken);

        var updated = await ResolveCoreAsync(db, canonicalDocumentId, current.Policy.Version, sourceType, cancellationToken)
            ?? throw new InvalidOperationException("Updated document access policy could not be resolved.");
        var kmNotification = await KmMetadataChangeQueueService.TryQueueAccessPolicyChangeAsync(
            db, updated.Policy, isRevocation: false, actorAccount, now, cancellationToken);
        if (kmNotification is not null)
            await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);

        return new KmDocumentAccessPolicyMutationResult(
            updated.Policy,
            kmNotification,
            kmNotification is not null ? "QueuedForKmSync" : "PullOnlyUntilAnalyzed");
    }

    public async Task<KmDocumentAccessPolicyMutationResult> RevokePolicyAsync(
        ClaimsPrincipal actor,
        Guid documentId,
        KmDocumentAccessPolicyRevokeRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (documentId == Guid.Empty)
            throw new ArgumentException("DocumentId is required.", nameof(documentId));
        var reason = CleanOptional(request.Reason, 500);
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A revocation reason is required.", nameof(request));
        if (!string.IsNullOrWhiteSpace(request.SourceType) &&
            !KmAnalysisSourceTypes.All.Contains(request.SourceType))
            throw new ArgumentException("Unknown sourceType.", nameof(request));
        var actorAccount = RequireActorAccount(actor);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;

        var current = await ResolveCoreAsync(db, documentId, version: null, request.SourceType, cancellationToken)
            ?? throw new KeyNotFoundException("Document was not found.");
        var canonicalDocumentId = current.Policy.DocumentId;
        var sourceType = current.Policy.SourceType;
        var now = UtcNow();
        var nextVersion = await NextPermissionVersionAsync(db, canonicalDocumentId, sourceType, cancellationToken);
        var stored = new StoredAccessPolicy(
            current.Policy.AccessScope,
            current.Policy.OwningDepartment,
            SharedTechnicalApproved: false,
            AllowedDepartments: [],
            AllowedAccounts: [],
            IsRevoked: true,
            RevokedAt: new DateTimeOffset(now));
        var details = SerializeStoredPolicy(stored);

        db.ApprovalAuditEvents.Add(ApprovalAuditEvent.Create(
            submissionId: canonicalDocumentId,
            menuCode: sourceType,
            moduleCode: KmDocumentAccessPolicySchema.AuditModuleCode,
            action: ApprovalAuditActions.DocumentAccessPolicyRevoked,
            actor: actorAccount,
            when: now,
            from: null,
            to: null,
            reason: reason,
            attempt: nextVersion,
            details: details));
        await db.SaveChangesAsync(cancellationToken);

        var updated = await ResolveCoreAsync(db, canonicalDocumentId, current.Policy.Version, sourceType, cancellationToken)
            ?? throw new InvalidOperationException("Revoked document access policy could not be resolved.");
        var kmNotification = await KmMetadataChangeQueueService.TryQueueAccessPolicyChangeAsync(
            db, updated.Policy, isRevocation: true, actorAccount, now, cancellationToken);
        if (kmNotification is not null)
            await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);

        return new KmDocumentAccessPolicyMutationResult(
            updated.Policy,
            kmNotification,
            kmNotification is not null ? "QueuedForKmSync" : "PullOnlyUntilAnalyzed");
    }

    private static async Task<KmResolvedDocumentAccessPolicy?> ResolveCoreAsync(
        AppDbContext db,
        Guid documentId,
        int? version,
        string? sourceType,
        CancellationToken cancellationToken)
    {
        if (sourceType is null or KmAnalysisSourceTypes.TestReport)
        {
            var resolved = await TryResolveTestReportAsync(db, documentId, version, cancellationToken);
            if (resolved is not null || sourceType == KmAnalysisSourceTypes.TestReport) return resolved;
        }

        if (sourceType is null or KmAnalysisSourceTypes.VerificationApplicationAttachment)
        {
            var resolved = await TryResolveVerificationAttachmentAsync(db, documentId, version, cancellationToken);
            if (resolved is not null || sourceType == KmAnalysisSourceTypes.VerificationApplicationAttachment) return resolved;
        }

        if (sourceType is null or KmAnalysisSourceTypes.DocumentLibraryFile)
        {
            var resolved = await TryResolveDocumentLibraryFileAsync(db, documentId, version, cancellationToken);
            if (resolved is not null || sourceType == KmAnalysisSourceTypes.DocumentLibraryFile) return resolved;
        }

        if (sourceType is null or KmAnalysisSourceTypes.EquipmentAttachment)
        {
            var resolved = await TryResolveEquipmentAttachmentAsync(db, documentId, version, cancellationToken);
            if (resolved is not null || sourceType == KmAnalysisSourceTypes.EquipmentAttachment) return resolved;
        }

        if (sourceType is null or KmAnalysisSourceTypes.VendorFile)
        {
            var resolved = await TryResolveVendorFileAsync(db, documentId, version, cancellationToken);
            if (resolved is not null || sourceType == KmAnalysisSourceTypes.VendorFile) return resolved;
        }

        return null;
    }

    private static async Task<KmResolvedDocumentAccessPolicy?> TryResolveTestReportAsync(
        AppDbContext db,
        Guid documentId,
        int? version,
        CancellationToken cancellationToken)
    {
        var versions = await db.ModuleCaseFiles.AsNoTracking()
            .Include(x => x.Record)
            .Where(x => x.FileKind == ModuleCaseFileKinds.TestReport &&
                (x.DocumentId == documentId || x.Id == documentId))
            .OrderByDescending(x => x.VersionNo)
            .ToListAsync(cancellationToken);
        if (versions.Count == 0) return null;

        var canonicalDocId = versions[0].DocumentId != Guid.Empty ? versions[0].DocumentId : versions[0].Id;
        var allForDoc = await db.ModuleCaseFiles.AsNoTracking()
            .Include(x => x.Record)
            .Where(x => x.FileKind == ModuleCaseFileKinds.TestReport && x.DocumentId == canonicalDocId)
            .OrderByDescending(x => x.VersionNo)
            .ToListAsync(cancellationToken);
        if (allForDoc.Count == 0) allForDoc = versions;

        var target = version.HasValue
            ? allForDoc.SingleOrDefault(x => x.VersionNo == version.Value)
            : allForDoc.FirstOrDefault(x => x.IsFinal) ?? allForDoc[0];
        if (target is null) return null;

        var maxPublishedVersion = allForDoc
            .Where(x => x.ReviewStatus == TestReportReviewStatuses.Approved && x.IsRawDataExported)
            .Select(x => (int?)x.VersionNo)
            .Max() ?? target.VersionNo;
        var currentVersion = Math.Max(maxPublishedVersion, allForDoc[0].VersionNo);

        var deletionHold = await VerificationCaseDeletionHold.IsActiveAsync(db, target.RecordId, cancellationToken);
        var hasUncommittedSubmission = await db.PendingSubmissions.AsNoTracking()
            .AnyAsync(x => x.Id == target.Id && x.Status != ApprovalStatus.Committed, cancellationToken);
        var approvalMode = await ResolveTestReportApprovalModeAsync(db, target, cancellationToken);

        // Owning department comes strictly from VerificationApplication.Department -> ModuleRecord.RequestDepartment.
        // Never fall back to CSIT executing department or LLM metadata.
        var appDepartment = await db.VerificationApplications.AsNoTracking()
            .Where(x => x.ModuleRecordId == target.RecordId)
            .Select(x => x.Department)
            .SingleOrDefaultAsync(cancellationToken);
        var derivedDepartment = NormalizeDepartment(appDepartment)
            ?? NormalizeDepartment(target.Record?.RequestDepartment);

        var explicitOverride = await GetLatestExplicitPolicyAsync(
            db, canonicalDocId, KmAnalysisSourceTypes.TestReport, cancellationToken);
        // TestReport owningDepartment MUST always originate from source business records
        // and cannot be transferred or bypassed via ACL overrides or grants.
        var owningDepartment = derivedDepartment;
        var grants = new KmDocumentApprovedGrants(false, [], []);
        var permissionVersion = explicitOverride?.PermissionVersion ?? 1;
        var explicitlyRevoked = explicitOverride?.Policy.IsRevoked == true;

        var isApprovedFormal = target.ReviewStatus == TestReportReviewStatuses.Approved &&
            target.IsRawDataExported && !hasUncommittedSubmission;
        var isCurrent = !deletionHold && !explicitlyRevoked && isApprovedFormal &&
            target.IsFinal && target.VersionNo >= maxPublishedVersion;

        var accessScope = string.IsNullOrWhiteSpace(owningDepartment)
            ? KmDocumentAccessScopes.Unclassified
            : KmDocumentAccessScopes.DepartmentExclusive;

        var (publicationStatus, effectiveStatus, isRevoked, revokedAt) = ComputeLifecycleStatuses(
            isDeletedOrHeld: deletionHold || target.ReviewStatus == TestReportReviewStatuses.Rejected,
            explicitlyRevoked: explicitlyRevoked,
            explicitRevokedAt: explicitOverride?.Policy.RevokedAt,
            isPublished: isApprovedFormal,
            isCurrent: isCurrent,
            isUnclassified: accessScope == KmDocumentAccessScopes.Unclassified,
            fallbackTimestamp: UtcOffset(target.UpdatedAt));

        var policyUpdatedAt = explicitOverride?.OccurredAt ?? UtcOffset(target.UpdatedAt);
        var policy = KmDocumentAccessPolicy.Create(
            canonicalDocId,
            target.VersionNo,
            KmAnalysisSourceTypes.TestReport,
            target.Id,
            owningDepartment,
            accessScope,
            isRevoked ? new KmDocumentApprovedGrants(false, [], []) : grants,
            permissionVersion,
            effectiveStatus,
            isRevoked,
            revokedAt,
            isCurrent,
            currentVersion,
            publicationStatus,
            approvalMode,
            policyUpdatedAt);
        return new KmResolvedDocumentAccessPolicy(policy, target.FileName, EquipmentId: null, AlternateDocumentId: target.Id);
    }

    private static async Task<KmResolvedDocumentAccessPolicy?> TryResolveVerificationAttachmentAsync(
        AppDbContext db,
        Guid documentId,
        int? version,
        CancellationToken cancellationToken)
    {
        var attachment = await db.VerificationApplicationFiles.AsNoTracking()
            .Include(x => x.VerificationApplication)
            .Include(x => x.DocumentLibraryFile)
            .SingleOrDefaultAsync(x => x.DocumentLibraryFileId == documentId || x.Id == documentId,
                cancellationToken);
        if (attachment?.VerificationApplication is null || attachment.DocumentLibraryFile is null)
            return null;
        var fileVersion = attachment.DocumentLibraryFile.Version < 1 ? 1 : attachment.DocumentLibraryFile.Version;
        if (version.HasValue && version.Value != fileVersion) return null;

        var canonicalDocId = attachment.DocumentLibraryFileId ?? attachment.DocumentLibraryFile.Id;
        var app = attachment.VerificationApplication;
        var deletionHold = await DocumentLibraryFileDeletionHold.ExistsAsync(db, canonicalDocId, cancellationToken) ||
            (app.ModuleRecordId is { } recordId &&
             await VerificationCaseDeletionHold.IsActiveAsync(db, recordId, cancellationToken));

        var explicitOverride = await GetLatestExplicitPolicyAsync(
            db, canonicalDocId, KmAnalysisSourceTypes.VerificationApplicationAttachment, cancellationToken);
        var owningDepartment = explicitOverride?.Policy.OwningDepartment ?? NormalizeDepartment(app.Department);
        var grants = explicitOverride is not null && !explicitOverride.Policy.IsRevoked
            ? new KmDocumentApprovedGrants(
                SharedTechnicalApproved: false,
                explicitOverride.Policy.AllowedDepartments ?? [],
                explicitOverride.Policy.AllowedAccounts ?? [])
            : new KmDocumentApprovedGrants(false, [], []);
        var permissionVersion = explicitOverride?.PermissionVersion ?? 1;
        var explicitlyRevoked = explicitOverride?.Policy.IsRevoked == true;

        var isPublished = app.Status == VerificationApplicationStatus.Accepted &&
            attachment.DocumentLibraryFile.StorageArea == DocumentStorageAreas.Library;
        var isCurrent = !deletionHold && !explicitlyRevoked && isPublished;
        var accessScope = string.IsNullOrWhiteSpace(owningDepartment)
            ? KmDocumentAccessScopes.Unclassified
            : KmDocumentAccessScopes.DepartmentExclusive;

        var (publicationStatus, effectiveStatus, isRevoked, revokedAt) = ComputeLifecycleStatuses(
            isDeletedOrHeld: deletionHold || app.Status == VerificationApplicationStatus.Rejected,
            explicitlyRevoked: explicitlyRevoked,
            explicitRevokedAt: explicitOverride?.Policy.RevokedAt,
            isPublished: isPublished,
            isCurrent: isCurrent,
            isUnclassified: accessScope == KmDocumentAccessScopes.Unclassified,
            fallbackTimestamp: UtcOffset(app.UpdatedAt));

        var approvalMode = await ResolveApprovalModeAsync(
            db, app.Id, "verification-applications",
            hasApprovedRecord: app.Status == VerificationApplicationStatus.Accepted && app.AcceptedAt.HasValue,
            cancellationToken);

        var policy = KmDocumentAccessPolicy.Create(
            canonicalDocId,
            fileVersion,
            KmAnalysisSourceTypes.VerificationApplicationAttachment,
            attachment.Id,
            owningDepartment,
            accessScope,
            isRevoked ? new KmDocumentApprovedGrants(false, [], []) : grants,
            permissionVersion,
            effectiveStatus,
            isRevoked,
            revokedAt,
            isCurrent,
            fileVersion,
            publicationStatus,
            approvalMode,
            explicitOverride?.OccurredAt ?? UtcOffset(app.UpdatedAt));
        return new KmResolvedDocumentAccessPolicy(
            policy,
            attachment.DocumentLibraryFile.OriginalFileName,
            EquipmentId: null,
            AlternateDocumentId: attachment.Id);
    }

    private static async Task<KmResolvedDocumentAccessPolicy?> TryResolveDocumentLibraryFileAsync(
        AppDbContext db,
        Guid documentId,
        int? version,
        CancellationToken cancellationToken)
    {
        var matches = await db.DocumentLibraryFiles.AsNoTracking()
            .Include(x => x.ProcessingJob)
            .Include(x => x.Folder)
            .Where(x => x.DocumentId == documentId || x.Id == documentId)
            .OrderByDescending(x => x.Version)
            .ToListAsync(cancellationToken);
        if (matches.Count == 0) return null;

        var canonicalDocId = matches[0].DocumentId == Guid.Empty ? matches[0].Id : matches[0].DocumentId;
        var allForDoc = await db.DocumentLibraryFiles.AsNoTracking()
            .Include(x => x.ProcessingJob)
            .Include(x => x.Folder)
            .Where(x => x.DocumentId == canonicalDocId || (x.DocumentId == Guid.Empty && x.Id == canonicalDocId))
            .OrderByDescending(x => x.Version)
            .ToListAsync(cancellationToken);
        if (allForDoc.Count == 0) allForDoc = matches;

        var target = version.HasValue
            ? allForDoc.SingleOrDefault(x => (x.Version < 1 ? 1 : x.Version) == version.Value)
            : allForDoc[0];
        if (target is null) return null;

        var targetVersion = target.Version < 1 ? 1 : target.Version;
        var maxVersion = allForDoc.Max(x => x.Version < 1 ? 1 : x.Version);
        var deletionHold = await DocumentLibraryFileDeletionHold.ExistsAsync(db, target.Id, cancellationToken);
        var approvalMode = await ResolveApprovalModeAsync(
            db, target.Id, "document-library", hasApprovedRecord: false, cancellationToken);
        var hasApprovalEvidence = approvalMode is KmV2ApprovalModes.Approved or KmV2ApprovalModes.ApprovalBypassed;
        var isPublished = target.StorageArea == DocumentStorageAreas.Library &&
            target.ProcessingJob?.ArchiveStatus == DocumentArchiveStatuses.Completed &&
            hasApprovalEvidence;

        // Legacy DocumentLibraryFile without explicit ACL record MUST remain Unclassified (fail-closed).
        // Technical folder category (e.g. Wi-Fi, LTE, 5G) and ApprovalBypassed NEVER auto-grant SharedTechnical.
        var explicitOverride = await GetLatestExplicitPolicyAsync(
            db, canonicalDocId, KmAnalysisSourceTypes.DocumentLibraryFile, cancellationToken);
        var accessScope = explicitOverride?.Policy.AccessScope ?? KmDocumentAccessScopes.Unclassified;
        var owningDepartment = explicitOverride?.Policy.OwningDepartment;
        var grants = explicitOverride is not null && !explicitOverride.Policy.IsRevoked &&
            accessScope != KmDocumentAccessScopes.CsitInternal
            ? new KmDocumentApprovedGrants(
                explicitOverride.Policy.SharedTechnicalApproved &&
                    accessScope == KmDocumentAccessScopes.SharedTechnical,
                explicitOverride.Policy.AllowedDepartments ?? [],
                explicitOverride.Policy.AllowedAccounts ?? [])
            : new KmDocumentApprovedGrants(false, [], []);
        var permissionVersion = explicitOverride?.PermissionVersion ?? 1;
        var explicitlyRevoked = explicitOverride?.Policy.IsRevoked == true;

        var isCurrent = !deletionHold && !explicitlyRevoked && isPublished && targetVersion >= maxVersion;
        var isUnclassified = accessScope == KmDocumentAccessScopes.Unclassified ||
            (accessScope == KmDocumentAccessScopes.SharedTechnical && !grants.SharedTechnicalApproved) ||
            (accessScope == KmDocumentAccessScopes.DepartmentExclusive && string.IsNullOrWhiteSpace(owningDepartment));

        var (publicationStatus, effectiveStatus, isRevoked, revokedAt) = ComputeLifecycleStatuses(
            isDeletedOrHeld: deletionHold,
            explicitlyRevoked: explicitlyRevoked,
            explicitRevokedAt: explicitOverride?.Policy.RevokedAt,
            isPublished: isPublished,
            isCurrent: isCurrent,
            isUnclassified: isUnclassified,
            fallbackTimestamp: UtcOffset(target.ProcessingJob?.ArchivedAt ?? target.UploadedAt));

        var policy = KmDocumentAccessPolicy.Create(
            canonicalDocId,
            targetVersion,
            KmAnalysisSourceTypes.DocumentLibraryFile,
            target.Id,
            owningDepartment,
            accessScope,
            isRevoked ? new KmDocumentApprovedGrants(false, [], []) : grants,
            permissionVersion,
            effectiveStatus,
            isRevoked,
            revokedAt,
            isCurrent,
            maxVersion,
            publicationStatus,
            approvalMode,
            explicitOverride?.OccurredAt ?? UtcOffset(target.ProcessingJob?.UpdatedAt ?? target.UploadedAt));
        return new KmResolvedDocumentAccessPolicy(
            policy,
            target.OriginalFileName,
            EquipmentId: null,
            AlternateDocumentId: target.Id);
    }

    private static async Task<KmResolvedDocumentAccessPolicy?> TryResolveEquipmentAttachmentAsync(
        AppDbContext db,
        Guid documentId,
        int? version,
        CancellationToken cancellationToken)
    {
        if (version.HasValue && version.Value != 1) return null;
        var file = await db.ApparatusFiles.AsNoTracking()
            .Include(x => x.Apparatus).ThenInclude(x => x.DepartmentOption)
            .SingleOrDefaultAsync(x => x.Id == documentId, cancellationToken);
        if (file?.Apparatus is null || file.Apparatus.ModuleCode != "equipment") return null;

        var deletionHold = await db.EquipmentFileDeletionJobs.AsNoTracking()
            .AnyAsync(x => x.ApparatusFileId == file.Id, cancellationToken) ||
            await db.EquipmentDeletionJobs.AsNoTracking()
            .AnyAsync(x => x.EquipmentId == file.ApparatusId &&
                x.Status != EquipmentDeletionStatuses.Completed, cancellationToken);

        var approvalMode = await ResolveApprovalModeAsync(
            db, file.Id, "equipment", hasApprovedRecord: false, cancellationToken);
        var hasApprovalEvidence = approvalMode is KmV2ApprovalModes.Approved or KmV2ApprovalModes.ApprovalBypassed;
        var isPublished = file.ArchiveStatus == FileArchiveStatuses.Archived && hasApprovalEvidence;

        var explicitOverride = await GetLatestExplicitPolicyAsync(
            db, file.Id, KmAnalysisSourceTypes.EquipmentAttachment, cancellationToken);
        var accessScope = explicitOverride?.Policy.AccessScope ?? KmDocumentAccessScopes.CsitInternal;
        var owningDepartment = explicitOverride?.Policy.OwningDepartment
            ?? NormalizeDepartment(file.Apparatus.DepartmentOption?.Value)
            ?? KmDocumentAccessPolicySchema.CsitInternalDepartment;
        var grants = explicitOverride is not null && !explicitOverride.Policy.IsRevoked &&
            accessScope != KmDocumentAccessScopes.CsitInternal
            ? new KmDocumentApprovedGrants(
                explicitOverride.Policy.SharedTechnicalApproved &&
                    accessScope == KmDocumentAccessScopes.SharedTechnical,
                explicitOverride.Policy.AllowedDepartments ?? [],
                explicitOverride.Policy.AllowedAccounts ?? [])
            : new KmDocumentApprovedGrants(false, [], []);
        var permissionVersion = explicitOverride?.PermissionVersion ?? 1;
        var explicitlyRevoked = explicitOverride?.Policy.IsRevoked == true;
        var isCurrent = !deletionHold && !explicitlyRevoked && isPublished;

        var (publicationStatus, effectiveStatus, isRevoked, revokedAt) = ComputeLifecycleStatuses(
            isDeletedOrHeld: deletionHold,
            explicitlyRevoked: explicitlyRevoked,
            explicitRevokedAt: explicitOverride?.Policy.RevokedAt,
            isPublished: isPublished,
            isCurrent: isCurrent,
            isUnclassified: accessScope == KmDocumentAccessScopes.Unclassified,
            fallbackTimestamp: UtcOffset(file.ArchiveUpdatedAt ?? file.CreatedAt));

        var policy = KmDocumentAccessPolicy.Create(
            file.Id,
            1,
            KmAnalysisSourceTypes.EquipmentAttachment,
            file.Id,
            owningDepartment,
            accessScope,
            isRevoked ? new KmDocumentApprovedGrants(false, [], []) : grants,
            permissionVersion,
            effectiveStatus,
            isRevoked,
            revokedAt,
            isCurrent,
            1,
            publicationStatus,
            approvalMode,
            explicitOverride?.OccurredAt ?? UtcOffset(file.ArchiveUpdatedAt ?? file.CreatedAt));
        return new KmResolvedDocumentAccessPolicy(
            policy,
            file.OriginalFileName ?? file.FileName,
            EquipmentId: file.ApparatusId,
            AlternateDocumentId: null);
    }

    private static async Task<KmResolvedDocumentAccessPolicy?> TryResolveVendorFileAsync(
        AppDbContext db,
        Guid documentId,
        int? version,
        CancellationToken cancellationToken)
    {
        if (version.HasValue && version.Value != 1) return null;
        var file = await db.VendorFiles.AsNoTracking()
            .Include(x => x.Vendor)
            .SingleOrDefaultAsync(x => x.Id == documentId, cancellationToken);
        if (file?.Vendor is null) return null;

        var deletionHold = await db.VendorFileDeletionJobs.AsNoTracking()
            .AnyAsync(x => x.VendorFileId == file.Id, cancellationToken);
        var approvalMode = file.ApprovalOperationId.HasValue
            ? await ResolveApprovalModeAsync(
                db, file.ApprovalOperationId.Value, "vendor", hasApprovedRecord: false, cancellationToken)
            : "None";
        var hasApprovalEvidence = approvalMode is KmV2ApprovalModes.Approved or KmV2ApprovalModes.ApprovalBypassed;
        var isPublished = file.ArchiveStatus == FileArchiveStatuses.Archived &&
            file.ApprovalOperationId.HasValue && file.ApprovedAt.HasValue &&
            !string.IsNullOrWhiteSpace(file.ApprovedBy) && hasApprovalEvidence;

        var explicitOverride = await GetLatestExplicitPolicyAsync(
            db, file.Id, KmAnalysisSourceTypes.VendorFile, cancellationToken);
        var accessScope = explicitOverride?.Policy.AccessScope ?? KmDocumentAccessScopes.CsitInternal;
        var owningDepartment = explicitOverride?.Policy.OwningDepartment
            ?? KmDocumentAccessPolicySchema.CsitInternalDepartment;
        var grants = explicitOverride is not null && !explicitOverride.Policy.IsRevoked &&
            accessScope != KmDocumentAccessScopes.CsitInternal
            ? new KmDocumentApprovedGrants(
                explicitOverride.Policy.SharedTechnicalApproved &&
                    accessScope == KmDocumentAccessScopes.SharedTechnical,
                explicitOverride.Policy.AllowedDepartments ?? [],
                explicitOverride.Policy.AllowedAccounts ?? [])
            : new KmDocumentApprovedGrants(false, [], []);
        var permissionVersion = explicitOverride?.PermissionVersion ?? 1;
        var explicitlyRevoked = explicitOverride?.Policy.IsRevoked == true;
        var isCurrent = !deletionHold && !explicitlyRevoked && isPublished;

        var (publicationStatus, effectiveStatus, isRevoked, revokedAt) = ComputeLifecycleStatuses(
            isDeletedOrHeld: deletionHold,
            explicitlyRevoked: explicitlyRevoked,
            explicitRevokedAt: explicitOverride?.Policy.RevokedAt,
            isPublished: isPublished,
            isCurrent: isCurrent,
            isUnclassified: accessScope == KmDocumentAccessScopes.Unclassified,
            fallbackTimestamp: UtcOffset(file.ArchiveUpdatedAt));

        var policy = KmDocumentAccessPolicy.Create(
            file.Id,
            1,
            KmAnalysisSourceTypes.VendorFile,
            file.Id,
            owningDepartment,
            accessScope,
            isRevoked ? new KmDocumentApprovedGrants(false, [], []) : grants,
            permissionVersion,
            effectiveStatus,
            isRevoked,
            revokedAt,
            isCurrent,
            1,
            publicationStatus,
            approvalMode,
            explicitOverride?.OccurredAt ?? UtcOffset(file.ArchiveUpdatedAt));
        return new KmResolvedDocumentAccessPolicy(
            policy,
            file.OriginalFileName,
            EquipmentId: null,
            AlternateDocumentId: null);
    }

    private static (string PublicationStatus, string EffectiveStatus, bool IsRevoked, DateTimeOffset? RevokedAt)
        ComputeLifecycleStatuses(
            bool isDeletedOrHeld,
            bool explicitlyRevoked,
            DateTimeOffset? explicitRevokedAt,
            bool isPublished,
            bool isCurrent,
            bool isUnclassified,
            DateTimeOffset fallbackTimestamp)
    {
        if (isDeletedOrHeld || explicitlyRevoked)
        {
            return (KmDocumentPublicationStatuses.Revoked, KmDocumentEffectiveStatuses.Revoked,
                true, explicitRevokedAt ?? fallbackTimestamp);
        }

        if (!isPublished)
        {
            return (KmDocumentPublicationStatuses.Inactive, KmDocumentEffectiveStatuses.Revoked,
                false, null);
        }

        if (!isCurrent)
        {
            return (KmDocumentPublicationStatuses.Superseded, KmDocumentEffectiveStatuses.Superseded,
                false, null);
        }

        if (isUnclassified)
        {
            return (KmDocumentPublicationStatuses.Published, KmDocumentEffectiveStatuses.Unclassified,
                false, null);
        }

        return (KmDocumentPublicationStatuses.Published, KmDocumentEffectiveStatuses.Active,
            false, null);
    }

    private static async Task<string> ResolveTestReportApprovalModeAsync(
        AppDbContext db,
        ModuleCaseFile file,
        CancellationToken cancellationToken)
    {
        var bypassed = await db.ApprovalAuditEvents.AsNoTracking()
            .AnyAsync(x => x.SubmissionId == file.Id &&
                x.Action == ApprovalAuditActions.ApprovalBypassed, cancellationToken);
        if (bypassed) return KmV2ApprovalModes.ApprovalBypassed;
        return file.ReviewedAt.HasValue && !string.IsNullOrWhiteSpace(file.ReviewedBy)
            ? KmV2ApprovalModes.Approved
            : "None";
    }

    private static async Task<string> ResolveApprovalModeAsync(
        AppDbContext db,
        Guid referenceId,
        string moduleCode,
        bool hasApprovedRecord,
        CancellationToken cancellationToken)
    {
        var approved = await db.PendingSubmissions.AsNoTracking()
            .AnyAsync(x => x.Id == referenceId && x.SourceModuleCode == moduleCode &&
                x.Status == ApprovalStatus.Committed &&
                x.ReviewerAccount != null && x.ReviewedAt != null, cancellationToken);
        if (approved) return KmV2ApprovalModes.Approved;

        var bypassed = await db.ApprovalAuditEvents.AsNoTracking()
            .AnyAsync(x => x.SubmissionId == referenceId && x.SourceModuleCode == moduleCode &&
                x.Action == ApprovalAuditActions.ApprovalBypassed, cancellationToken);
        if (bypassed) return KmV2ApprovalModes.ApprovalBypassed;

        return hasApprovedRecord ? KmV2ApprovalModes.Approved : "None";
    }

    private static async Task<ExplicitPolicyRecord?> GetLatestExplicitPolicyAsync(
        AppDbContext db,
        Guid canonicalDocumentId,
        string sourceType,
        CancellationToken cancellationToken)
    {
        var audit = await db.ApprovalAuditEvents.AsNoTracking()
            .Where(x => x.SubmissionId == canonicalDocumentId &&
                x.SourceModuleCode == KmDocumentAccessPolicySchema.AuditModuleCode &&
                x.SourceMenuCode == sourceType &&
                (x.Action == ApprovalAuditActions.DocumentAccessPolicyUpdated ||
                 x.Action == ApprovalAuditActions.DocumentAccessPolicyRevoked))
            .OrderByDescending(x => x.AttemptNumber ?? 0)
            .ThenByDescending(x => x.OccurredAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (audit is null || string.IsNullOrWhiteSpace(audit.Details)) return null;

        try
        {
            var stored = JsonSerializer.Deserialize<StoredAccessPolicy>(audit.Details, JsonOptions);
            if (stored is null || !KmDocumentAccessScopes.All.Contains(stored.AccessScope))
                return null;
            var permissionVersion = Math.Max(2, audit.AttemptNumber ?? 2);
            return new ExplicitPolicyRecord(stored, permissionVersion, UtcOffset(audit.OccurredAt));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<int> NextPermissionVersionAsync(
        AppDbContext db,
        Guid canonicalDocumentId,
        string sourceType,
        CancellationToken cancellationToken)
    {
        var latest = await db.ApprovalAuditEvents.AsNoTracking()
            .Where(x => x.SubmissionId == canonicalDocumentId &&
                x.SourceModuleCode == KmDocumentAccessPolicySchema.AuditModuleCode &&
                x.SourceMenuCode == sourceType &&
                (x.Action == ApprovalAuditActions.DocumentAccessPolicyUpdated ||
                 x.Action == ApprovalAuditActions.DocumentAccessPolicyRevoked))
            .Select(x => x.AttemptNumber)
            .MaxAsync(cancellationToken);
        // Baseline implicit policy is version 1; first explicit mutation is version 2.
        return latest.HasValue ? Math.Max(2, latest.Value + 1) : 2;
    }

    private static string SerializeStoredPolicy(StoredAccessPolicy stored)
    {
        var json = JsonSerializer.Serialize(stored, JsonOptions);
        if (json.Length > MaxStoredDetailsLength)
            throw new ArgumentException("Access policy grant list exceeds storage limits.");
        return json;
    }

    private static IReadOnlyList<string> NormalizeGrantList(
        IReadOnlyList<string>? values,
        string fieldName,
        bool lowerCase = false)
    {
        if (values is null || values.Count == 0) return [];
        if (values.Count > MaxGrantEntries)
            throw new ArgumentException($"{fieldName} cannot exceed {MaxGrantEntries} entries.", fieldName);
        var normalized = new List<string>(values.Count);
        foreach (var raw in values)
        {
            var cleaned = raw?.Trim();
            if (string.IsNullOrWhiteSpace(cleaned) || cleaned.Length > MaxGrantValueLength)
                throw new ArgumentException($"Invalid value in {fieldName}.", fieldName);
            normalized.Add(lowerCase ? cleaned.ToLowerInvariant() : cleaned);
        }
        return normalized
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string? NormalizeDepartment(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? CleanOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new ArgumentException($"Value exceeds {maxLength} characters.");
        return trimmed;
    }

    private static string RequireActorAccount(ClaimsPrincipal actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Identity?.IsAuthenticated != true)
            throw new UnauthorizedAccessException("Authentication is required.");
        var account = actor.FindFirstValue("account") ?? actor.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(account))
            throw new UnauthorizedAccessException("Account claim is required.");
        return account.Trim().ToLowerInvariant();
    }

    private DateTime UtcNow()
    {
        var utc = time.GetUtcNow().UtcDateTime;
        return new DateTime(utc.Ticks - utc.Ticks % 10, DateTimeKind.Utc);
    }

    private static DateTimeOffset UtcOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private sealed record StoredAccessPolicy(
        string AccessScope,
        string? OwningDepartment,
        bool SharedTechnicalApproved,
        IReadOnlyList<string> AllowedDepartments,
        IReadOnlyList<string> AllowedAccounts,
        bool IsRevoked,
        DateTimeOffset? RevokedAt);

    private sealed record ExplicitPolicyRecord(
        StoredAccessPolicy Policy,
        int PermissionVersion,
        DateTimeOffset OccurredAt);
}
