namespace SIT.DepartmentSystem.Web.Services.KmIntegration;

/// <summary>
/// Deterministic, fail-closed reference evaluator for the CSIT -> KM unified access policy contract.
/// Never relies on LLM inference, upload approval bypass, technical category, or Admin/TeamLeader
/// cross-department escalation.
/// </summary>
public static class KmDocumentAccessEvaluator
{
    public static KmDocumentAccessDecision Evaluate(
        KmIdentityAccessSubject? subject,
        KmDocumentAccessPolicy? policy)
    {
        if (subject is null || subject.Subject == Guid.Empty ||
            string.IsNullOrWhiteSpace(subject.Account) || !subject.IsActive)
        {
            return new(false, KmDocumentAccessDecisionReasons.DenyIdentityInactive,
                "Identity is inactive, revoked, or incomplete.");
        }

        if (subject.TokenSecurityVersion.HasValue &&
            (!subject.LiveSecurityVersion.HasValue ||
             subject.TokenSecurityVersion.Value != subject.LiveSecurityVersion.Value))
        {
            return new(false, KmDocumentAccessDecisionReasons.DenyIdentityVersionStale,
                "Identity security_version does not match the live Shared Identity version.");
        }

        if (subject.TokenAuthorizationVersion.HasValue &&
            (!subject.LiveAuthorizationVersion.HasValue ||
             subject.TokenAuthorizationVersion.Value != subject.LiveAuthorizationVersion.Value))
        {
            return new(false, KmDocumentAccessDecisionReasons.DenyIdentityVersionStale,
                "Identity authorization_version does not match the live Shared Identity version.");
        }

        if (policy is null || policy.DerivedFromLlm)
        {
            return new(false, KmDocumentAccessDecisionReasons.DenyUnclassifiedFailClosed,
                "Authoritative CSIT access policy is missing or invalid.");
        }

        if (policy.IsRevoked ||
            string.Equals(policy.EffectiveStatus, KmDocumentEffectiveStatuses.Revoked, StringComparison.Ordinal) ||
            string.Equals(policy.PublicationStatus, KmDocumentPublicationStatuses.Revoked, StringComparison.Ordinal))
        {
            return new(false, KmDocumentAccessDecisionReasons.DenyPolicyRevoked,
                "Document access policy is revoked or the document is under deletion.");
        }

        if (!policy.IsCurrentVersion ||
            string.Equals(policy.EffectiveStatus, KmDocumentEffectiveStatuses.Superseded, StringComparison.Ordinal) ||
            string.Equals(policy.PublicationStatus, KmDocumentPublicationStatuses.Superseded, StringComparison.Ordinal))
        {
            return new(false, KmDocumentAccessDecisionReasons.DenyVersionSuperseded,
                "Historical or superseded document versions are not readable.");
        }

        if (!string.Equals(policy.PublicationStatus, KmDocumentPublicationStatuses.Published, StringComparison.Ordinal))
        {
            return new(false, KmDocumentAccessDecisionReasons.DenyNotPublished,
                "Document is not in Published status.");
        }

        if (string.Equals(policy.EffectiveStatus, KmDocumentEffectiveStatuses.Unclassified, StringComparison.Ordinal) ||
            string.Equals(policy.AccessScope, KmDocumentAccessScopes.Unclassified, StringComparison.Ordinal) ||
            !string.Equals(policy.EffectiveStatus, KmDocumentEffectiveStatuses.Active, StringComparison.Ordinal))
        {
            return new(false, KmDocumentAccessDecisionReasons.DenyUnclassifiedFailClosed,
                "Unclassified or non-active documents are denied by default (fail-closed).");
        }

        var normalizedAccount = subject.Account.Trim().ToLowerInvariant();
        var normalizedDepartment = NormalizeDepartment(subject.Department);
        var isAuthorizedScope = string.Equals(subject.AccessScope, SystemAuthorization.AccessScopes.CsitStaff, StringComparison.Ordinal) ||
            string.Equals(subject.AccessScope, SystemAuthorization.AccessScopes.RdApplicant, StringComparison.Ordinal);
        if (!isAuthorizedScope)
        {
            return new(false, KmDocumentAccessDecisionReasons.DenyIdentityInactive,
                "Subject does not hold an authorized CSIT or RD access scope.");
        }

        var isCsitInternal = string.Equals(subject.AccessScope, SystemAuthorization.AccessScopes.CsitStaff,
            StringComparison.Ordinal);

        if (string.Equals(policy.AccessScope, KmDocumentAccessScopes.SharedTechnical, StringComparison.Ordinal))
        {
            // Test reports and verification application attachments can never be escalated to SharedTechnical.
            if (string.Equals(policy.SourceType, KmAnalysisSourceTypes.TestReport, StringComparison.Ordinal) ||
                string.Equals(policy.SourceType, KmAnalysisSourceTypes.VerificationApplicationAttachment, StringComparison.Ordinal))
            {
                return new(false, KmDocumentAccessDecisionReasons.DenyCrossDepartmentIsolation,
                    "Test reports and verification attachments cannot be globally shared.");
            }

            if (policy.ApprovedGrants is null || !policy.ApprovedGrants.SharedTechnicalApproved)
            {
                return new(false, KmDocumentAccessDecisionReasons.DenyUnclassifiedFailClosed,
                    "SharedTechnical scope requires explicit sharedTechnicalApproved=true.");
            }

            return new(true, KmDocumentAccessDecisionReasons.AllowSharedTechnical,
                "Authorized for explicitly approved shared technical knowledge.");
        }

        if (string.Equals(policy.AccessScope, KmDocumentAccessScopes.CsitInternal, StringComparison.Ordinal))
        {
            // CsitInternal documents strictly prohibit external department access; additional grants cannot bypass.
            if (isCsitInternal)
            {
                return new(true, KmDocumentAccessDecisionReasons.AllowCsitInternal,
                    "Authorized for CSIT internal document.");
            }

            return new(false, KmDocumentAccessDecisionReasons.DenyExternalCsitInternal,
                "External department personnel cannot access CSIT internal documents; grants cannot bypass CsitInternal isolation.");
        }

        if (string.Equals(policy.AccessScope, KmDocumentAccessScopes.DepartmentExclusive, StringComparison.Ordinal))
        {
            var owningDepartment = NormalizeDepartment(policy.OwningDepartment);
            if (string.IsNullOrWhiteSpace(owningDepartment))
            {
                return new(false, KmDocumentAccessDecisionReasons.DenyUnclassifiedFailClosed,
                    "DepartmentExclusive document has no authoritative owningDepartment.");
            }

            // Admin and TeamLeader NEVER automatically bypass department isolation.
            if (!string.IsNullOrWhiteSpace(normalizedDepartment) &&
                string.Equals(normalizedDepartment, owningDepartment, StringComparison.OrdinalIgnoreCase))
            {
                return new(true, KmDocumentAccessDecisionReasons.AllowOwningDepartment,
                    "Authorized as a member of the owning department.");
            }

            // TestReport and its derived analyses are strictly restricted to the owning department;
            // approvedGrants.departments, approvedGrants.accounts, Admin, and TeamLeader cannot bypass.
            if (string.Equals(policy.SourceType, KmAnalysisSourceTypes.TestReport, StringComparison.Ordinal))
            {
                return new(false, KmDocumentAccessDecisionReasons.DenyCrossDepartmentIsolation,
                    "TestReport access is strictly restricted to its owning department; explicit grants, Admin, and TeamLeader cannot bypass.");
            }

            if (HasExplicitGrant(policy.ApprovedGrants, normalizedDepartment, normalizedAccount))
            {
                return new(true, KmDocumentAccessDecisionReasons.AllowExplicitGrant,
                    "Authorized via explicit approved department/account grant.");
            }

            return new(false, KmDocumentAccessDecisionReasons.DenyCrossDepartmentIsolation,
                "Cross-department access is denied; Admin and TeamLeader roles do not bypass department isolation.");
        }

        return new(false, KmDocumentAccessDecisionReasons.DenyUnknownScope,
            "Unknown accessScope is denied by default (fail-closed).");
    }

    internal static string? NormalizeDepartment(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim();
    }

    private static bool HasExplicitGrant(
        KmDocumentApprovedGrants? grants,
        string? normalizedDepartment,
        string normalizedAccount)
    {
        if (grants is null) return false;
        if (grants.Accounts is not null &&
            grants.Accounts.Any(x => !string.IsNullOrWhiteSpace(x) &&
                string.Equals(x.Trim(), normalizedAccount, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (!string.IsNullOrWhiteSpace(normalizedDepartment) &&
            grants.Departments is not null &&
            grants.Departments.Any(x => !string.IsNullOrWhiteSpace(x) &&
                string.Equals(x.Trim(), normalizedDepartment, StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }
}
