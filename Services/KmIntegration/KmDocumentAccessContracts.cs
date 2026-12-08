using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SIT.DepartmentSystem.Web.Services.KmIntegration;

public static class KmDocumentAccessScopes
{
    public const string SharedTechnical = "SharedTechnical";
    public const string DepartmentExclusive = "DepartmentExclusive";
    public const string CsitInternal = "CsitInternal";
    public const string Unclassified = "Unclassified";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        SharedTechnical,
        DepartmentExclusive,
        CsitInternal,
        Unclassified
    };

    public static readonly IReadOnlySet<string> Assignable = new HashSet<string>(StringComparer.Ordinal)
    {
        SharedTechnical,
        DepartmentExclusive,
        CsitInternal
    };
}

public static class KmDocumentEffectiveStatuses
{
    public const string Active = "Active";
    public const string Revoked = "Revoked";
    public const string Superseded = "Superseded";
    public const string Unclassified = "Unclassified";
}

public static class KmDocumentPublicationStatuses
{
    public const string Published = "Published";
    public const string Superseded = "Superseded";
    public const string Revoked = "Revoked";
    public const string Inactive = "Inactive";
}

public static class KmDocumentAccessDecisionReasons
{
    public const string AllowSharedTechnical = "ALLOW_SHARED_TECHNICAL";
    public const string AllowOwningDepartment = "ALLOW_OWNING_DEPARTMENT";
    public const string AllowCsitInternal = "ALLOW_CSIT_INTERNAL";
    public const string AllowExplicitGrant = "ALLOW_EXPLICIT_GRANT";
    public const string DenyIdentityInactive = "DENY_IDENTITY_INACTIVE";
    public const string DenyIdentityVersionStale = "DENY_IDENTITY_VERSION_STALE";
    public const string DenyPolicyRevoked = "DENY_POLICY_REVOKED";
    public const string DenyVersionSuperseded = "DENY_VERSION_SUPERSEDED";
    public const string DenyNotPublished = "DENY_NOT_PUBLISHED";
    public const string DenyUnclassifiedFailClosed = "DENY_UNCLASSIFIED_FAIL_CLOSED";
    public const string DenyExternalCsitInternal = "DENY_EXTERNAL_CSIT_INTERNAL";
    public const string DenyCrossDepartmentIsolation = "DENY_CROSS_DEPARTMENT_ISOLATION";
    public const string DenyUnknownScope = "DENY_UNKNOWN_SCOPE";
}

public static class KmDocumentAccessPolicySchema
{
    public const string CurrentVersion = "1.0";
    public const string AuditModuleCode = "km-document-access-policy";
    public const string CsitInternalDepartment = "CSIT";
}

public sealed record KmDocumentApprovedGrants(
    bool SharedTechnicalApproved,
    IReadOnlyList<string> Departments,
    IReadOnlyList<string> Accounts);

public sealed record KmDocumentAccessEnforcementRules(
    bool AdminBypassesDepartmentIsolation,
    bool TeamLeaderBypassesDepartmentIsolation,
    bool ApprovalBypassGrantsCrossDepartmentShare,
    bool TechnicalCategoryGrantsShare,
    bool FailClosedOnUnknownOrRevoked)
{
    public static readonly KmDocumentAccessEnforcementRules Default = new(
        AdminBypassesDepartmentIsolation: false,
        TeamLeaderBypassesDepartmentIsolation: false,
        ApprovalBypassGrantsCrossDepartmentShare: false,
        TechnicalCategoryGrantsShare: false,
        FailClosedOnUnknownOrRevoked: true);
}

public sealed record KmDocumentAccessPolicy(
    string SchemaVersion,
    string SourceSystem,
    Guid DocumentId,
    int Version,
    string SourceType,
    Guid SourceEntityId,
    string? OwningDepartment,
    string AccessScope,
    KmDocumentApprovedGrants ApprovedGrants,
    int PermissionVersion,
    string EffectiveStatus,
    bool IsRevoked,
    DateTimeOffset? RevokedAt,
    bool IsCurrentVersion,
    int CurrentVersion,
    string PublicationStatus,
    string ApprovalMode,
    bool DerivedFromLlm,
    DateTimeOffset PolicyUpdatedAt,
    string PolicyHash,
    KmDocumentAccessEnforcementRules EnforcementRules)
{
    private static readonly JsonSerializerOptions HashJsonOptions = new(JsonSerializerDefaults.Web);

    public static KmDocumentAccessPolicy Create(
        Guid documentId,
        int version,
        string sourceType,
        Guid sourceEntityId,
        string? owningDepartment,
        string accessScope,
        KmDocumentApprovedGrants approvedGrants,
        int permissionVersion,
        string effectiveStatus,
        bool isRevoked,
        DateTimeOffset? revokedAt,
        bool isCurrentVersion,
        int currentVersion,
        string publicationStatus,
        string approvalMode,
        DateTimeOffset policyUpdatedAt)
    {
        var hashInput = new
        {
            SchemaVersion = KmDocumentAccessPolicySchema.CurrentVersion,
            SourceSystem = "CSIT",
            DocumentId = documentId,
            Version = version,
            SourceType = sourceType,
            SourceEntityId = sourceEntityId,
            OwningDepartment = owningDepartment,
            AccessScope = accessScope,
            ApprovedGrants = approvedGrants,
            PermissionVersion = permissionVersion,
            EffectiveStatus = effectiveStatus,
            IsRevoked = isRevoked,
            RevokedAt = revokedAt,
            IsCurrentVersion = isCurrentVersion,
            CurrentVersion = currentVersion,
            PublicationStatus = publicationStatus,
            ApprovalMode = approvalMode,
            DerivedFromLlm = false,
            EnforcementRules = KmDocumentAccessEnforcementRules.Default
        };
        var policyHash = Convert.ToHexString(
            SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(hashInput, HashJsonOptions)))
            .ToLowerInvariant();
        return new KmDocumentAccessPolicy(
            KmDocumentAccessPolicySchema.CurrentVersion,
            "CSIT",
            documentId,
            version,
            sourceType,
            sourceEntityId,
            owningDepartment,
            accessScope,
            approvedGrants,
            permissionVersion,
            effectiveStatus,
            isRevoked,
            revokedAt,
            isCurrentVersion,
            currentVersion,
            publicationStatus,
            approvalMode,
            DerivedFromLlm: false,
            policyUpdatedAt,
            policyHash,
            KmDocumentAccessEnforcementRules.Default);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KmDocumentAccessPolicyUpdateRequest(
    string? SourceType,
    string AccessScope,
    string? OwningDepartment,
    bool SharedTechnicalApproved,
    IReadOnlyList<string>? AllowedDepartments,
    IReadOnlyList<string>? AllowedAccounts,
    string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KmDocumentAccessPolicyRevokeRequest(
    string? SourceType,
    string Reason);

public sealed record KmDocumentAccessPolicyMutationResult(
    KmDocumentAccessPolicy Policy,
    KmMetadataChangeQueued? KmNotification,
    string NotificationStatus);

public sealed record KmIdentityAccessEnforcementRules(
    bool AdminBypassesDepartmentIsolation,
    bool TeamLeaderBypassesDepartmentIsolation,
    bool RejectOnVersionMismatch)
{
    public static readonly KmIdentityAccessEnforcementRules Default = new(
        AdminBypassesDepartmentIsolation: false,
        TeamLeaderBypassesDepartmentIsolation: false,
        RejectOnVersionMismatch: true);
}

public sealed record KmIdentityAccessStatusResponse(
    string SchemaVersion,
    string SourceSystem,
    Guid Subject,
    string Account,
    string? Department,
    string? AccessScope,
    bool IsCsitInternal,
    bool IsAdmin,
    bool IsTeamLeader,
    bool IsActive,
    long? SecurityVersion,
    long? AuthorizationVersion,
    DateTimeOffset CheckedAtUtc,
    KmIdentityAccessEnforcementRules EnforcementRules,
    string? KmAccessStatus = null,
    string? KmRole = null,
    long? KmAuthorizationVersion = null,
    bool CsitAccessActive = true);

public sealed record KmIdentityAccessSubject(
    Guid Subject,
    string Account,
    string? Department,
    string? AccessScope,
    bool IsAdmin,
    bool IsTeamLeader,
    bool IsActive,
    long? TokenSecurityVersion = null,
    long? TokenAuthorizationVersion = null,
    long? LiveSecurityVersion = null,
    long? LiveAuthorizationVersion = null);

public sealed record KmDocumentAccessDecision(
    bool Allowed,
    string ReasonCode,
    string Detail);
