using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SIT.DepartmentSystem.Web.Controllers;
using SIT.DepartmentSystem.Web.Data;
using SIT.DepartmentSystem.Web.Entities;
using SIT.DepartmentSystem.Web.Models;
using SIT.DepartmentSystem.Web.Services;
using SIT.DepartmentSystem.Web.Services.KmIntegration;

namespace ApprovalFramework.Tests;

public sealed class KmDocumentAccessContractTests
{
    private const string ShaA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string ShaB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static readonly KmIdentityAccessSubject CsitStaffUser = new(
        Guid.Parse("10000000-0000-4000-8000-000000000001"),
        "synth_csit_staff", "DA40", SystemAuthorization.AccessScopes.CsitStaff,
        IsAdmin: false, IsTeamLeader: false, IsActive: true,
        TokenSecurityVersion: 1, TokenAuthorizationVersion: 1,
        LiveSecurityVersion: 1, LiveAuthorizationVersion: 1);

    private static readonly KmIdentityAccessSubject CsitAdminLeaderUser = new(
        Guid.Parse("10000000-0000-4000-8000-000000000002"),
        "synth_csit_admin", "DA40", SystemAuthorization.AccessScopes.CsitStaff,
        IsAdmin: true, IsTeamLeader: true, IsActive: true,
        TokenSecurityVersion: 1, TokenAuthorizationVersion: 1,
        LiveSecurityVersion: 1, LiveAuthorizationVersion: 1);

    private static readonly KmIdentityAccessSubject RdAUser = new(
        Guid.Parse("10000000-0000-4000-8000-000000000003"),
        "synth_rda_eng", "RD-A", SystemAuthorization.AccessScopes.RdApplicant,
        IsAdmin: false, IsTeamLeader: false, IsActive: true,
        TokenSecurityVersion: 2, TokenAuthorizationVersion: 3,
        LiveSecurityVersion: 2, LiveAuthorizationVersion: 3);

    private static readonly KmIdentityAccessSubject RdBUser = new(
        Guid.Parse("10000000-0000-4000-8000-000000000004"),
        "synth_rdb_eng", "RD-B", SystemAuthorization.AccessScopes.RdApplicant,
        IsAdmin: false, IsTeamLeader: true, IsActive: true,
        TokenSecurityVersion: 2, TokenAuthorizationVersion: 4,
        LiveSecurityVersion: 2, LiveAuthorizationVersion: 4);

    [Fact]
    public async Task SharedTechnicalKnowledge_ExplicitApprovalAuthorizesCsitRdARdB_WhileUnclassifiedLegacyIsDenied()
    {
        var factory = new Factory();
        var doc = await SeedDocumentLibraryFileAsync(factory,
            l1Name: "技術文件", l2Name: "Wi-Fi", l3Name: "Wi-Fi7",
            fileName: "SYNTH-KM-ISO-wifi7-guide.pdf", approvalBypassed: true, verifiedAnalysis: false);

        var service = new KmDocumentAccessPolicyService(factory);

        // 1. Legacy/unclassified technical folder document (even with ApprovalBypassed) MUST fail closed!
        var legacyResolved = await service.ResolveAsync(doc.DocumentId, 1, KmAnalysisSourceTypes.DocumentLibraryFile);
        Assert.NotNull(legacyResolved);
        var legacyPolicy = legacyResolved!.Policy;
        Assert.Equal(KmDocumentAccessScopes.Unclassified, legacyPolicy.AccessScope);
        Assert.Equal(KmDocumentEffectiveStatuses.Unclassified, legacyPolicy.EffectiveStatus);
        Assert.False(legacyPolicy.ApprovedGrants.SharedTechnicalApproved);
        Assert.False(legacyPolicy.DerivedFromLlm);
        Assert.Equal(KmV2ApprovalModes.ApprovalBypassed, legacyPolicy.ApprovalMode);
        Assert.False(legacyPolicy.EnforcementRules.ApprovalBypassGrantsCrossDepartmentShare);
        Assert.False(legacyPolicy.EnforcementRules.TechnicalCategoryGrantsShare);

        foreach (var subject in new[] { CsitStaffUser, CsitAdminLeaderUser, RdAUser, RdBUser })
        {
            var decision = KmDocumentAccessEvaluator.Evaluate(subject, legacyPolicy);
            Assert.False(decision.Allowed);
            Assert.Equal(KmDocumentAccessDecisionReasons.DenyUnclassifiedFailClosed, decision.ReasonCode);
        }

        // 2. Explicitly approve SharedTechnical scope (e.g. Wi-Fi/LTE/5G/Small Cell/CPE knowledge)
        var updated = await service.UpdatePolicyAsync(
            AdminActor(),
            doc.DocumentId,
            new KmDocumentAccessPolicyUpdateRequest(
                KmAnalysisSourceTypes.DocumentLibraryFile,
                KmDocumentAccessScopes.SharedTechnical,
                OwningDepartment: "CSIT",
                SharedTechnicalApproved: true,
                AllowedDepartments: null,
                AllowedAccounts: null,
                Reason: "Explicitly approved Wi-Fi 7 shared technical knowledge"));

        Assert.Equal(2, updated.Policy.PermissionVersion);
        Assert.Equal(KmDocumentAccessScopes.SharedTechnical, updated.Policy.AccessScope);
        Assert.Equal(KmDocumentEffectiveStatuses.Active, updated.Policy.EffectiveStatus);
        Assert.True(updated.Policy.ApprovedGrants.SharedTechnicalApproved);
        Assert.True(updated.Policy.IsCurrentVersion);
        Assert.Equal(KmDocumentPublicationStatuses.Published, updated.Policy.PublicationStatus);

        foreach (var subject in new[] { CsitStaffUser, CsitAdminLeaderUser, RdAUser, RdBUser })
        {
            var decision = KmDocumentAccessEvaluator.Evaluate(subject, updated.Policy);
            Assert.True(decision.Allowed);
            Assert.Equal(KmDocumentAccessDecisionReasons.AllowSharedTechnical, decision.ReasonCode);
        }
    }

    [Fact]
    public async Task TestReport_EnforcesDepartmentIsolation_AndBlocksCrossDeptAndAdminBypass()
    {
        var factory = new Factory();
        var report = await SeedTestReportAsync(factory,
            applicantDepartment: "RD-A",
            fileName: "SYNTH-KM-ISO-rda-test-report.pdf",
            approvalBypassed: true);

        var service = new KmDocumentAccessPolicyService(factory);
        var resolved = await service.ResolveAsync(report.DocumentId, 1, KmAnalysisSourceTypes.TestReport);
        Assert.NotNull(resolved);
        var policy = resolved!.Policy;

        Assert.Equal(KmAnalysisSourceTypes.TestReport, policy.SourceType);
        Assert.Equal("RD-A", policy.OwningDepartment);
        Assert.Equal(KmDocumentAccessScopes.DepartmentExclusive, policy.AccessScope);
        Assert.Equal(KmDocumentEffectiveStatuses.Active, policy.EffectiveStatus);
        Assert.False(policy.ApprovedGrants.SharedTechnicalApproved);
        Assert.False(policy.EnforcementRules.AdminBypassesDepartmentIsolation);
        Assert.False(policy.EnforcementRules.TeamLeaderBypassesDepartmentIsolation);

        // Own department RD-A -> ALLOW
        var ownDept = KmDocumentAccessEvaluator.Evaluate(RdAUser, policy);
        Assert.True(ownDept.Allowed);
        Assert.Equal(KmDocumentAccessDecisionReasons.AllowOwningDepartment, ownDept.ReasonCode);

        // Cross-department RD-B -> DENY
        var crossDept = KmDocumentAccessEvaluator.Evaluate(RdBUser, policy);
        Assert.False(crossDept.Allowed);
        Assert.Equal(KmDocumentAccessDecisionReasons.DenyCrossDepartmentIsolation, crossDept.ReasonCode);

        // CSIT Admin + Team Leader -> MUST NOT automatically bypass department isolation!
        var adminAttempt = KmDocumentAccessEvaluator.Evaluate(CsitAdminLeaderUser, policy);
        Assert.False(adminAttempt.Allowed);
        Assert.Equal(KmDocumentAccessDecisionReasons.DenyCrossDepartmentIsolation, adminAttempt.ReasonCode);

        // CSIT regular staff -> DENY
        var csitStaffAttempt = KmDocumentAccessEvaluator.Evaluate(CsitStaffUser, policy);
        Assert.False(csitStaffAttempt.Allowed);
        Assert.Equal(KmDocumentAccessDecisionReasons.DenyCrossDepartmentIsolation, csitStaffAttempt.ReasonCode);

        // TestReport cannot be escalated to SharedTechnical even by an admin!
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdatePolicyAsync(
            AdminActor(),
            report.DocumentId,
            new KmDocumentAccessPolicyUpdateRequest(
                KmAnalysisSourceTypes.TestReport,
                KmDocumentAccessScopes.SharedTechnical,
                OwningDepartment: "RD-A",
                SharedTechnicalApproved: true,
                AllowedDepartments: null,
                AllowedAccounts: null,
                Reason: "Must fail")));
    }

    [Fact]
    public async Task VerificationAttachment_ForgedCrossDepartmentGrantStillDeniesRdBAndAdmin()
    {
        var factory = new Factory();
        var report = await SeedTestReportAsync(factory, "RD-A",
            "SYNTH-KM-ISO-attachment-boundary.pdf", approvalBypassed: true);
        var baseline = (await new KmDocumentAccessPolicyService(factory).ResolveAsync(
            report.DocumentId, 1, KmAnalysisSourceTypes.TestReport))!.Policy;
        var forged = baseline with
        {
            SourceType = KmAnalysisSourceTypes.VerificationApplicationAttachment,
            ApprovedGrants = new KmDocumentApprovedGrants(false, ["RD-B"], ["synth_rdb_eng"])
        };
        Assert.True(KmDocumentAccessEvaluator.Evaluate(RdAUser, forged).Allowed);
        Assert.Equal(KmDocumentAccessDecisionReasons.DenyCrossDepartmentIsolation,
            KmDocumentAccessEvaluator.Evaluate(RdBUser, forged).ReasonCode);
        Assert.Equal(KmDocumentAccessDecisionReasons.DenyCrossDepartmentIsolation,
            KmDocumentAccessEvaluator.Evaluate(CsitAdminLeaderUser, forged).ReasonCode);
    }

    [Fact]
    public async Task TestReport_WithMissingDepartment_FailsClosedAsUnclassified()
    {
        var factory = new Factory();
        var report = await SeedTestReportAsync(factory,
            applicantDepartment: null,
            fileName: "SYNTH-KM-ISO-unknown-dept-report.pdf",
            approvalBypassed: false);

        var service = new KmDocumentAccessPolicyService(factory);
        var resolved = await service.ResolveAsync(report.DocumentId, 1, KmAnalysisSourceTypes.TestReport);
        Assert.NotNull(resolved);
        Assert.Null(resolved!.Policy.OwningDepartment);
        Assert.Equal(KmDocumentAccessScopes.Unclassified, resolved.Policy.AccessScope);
        Assert.Equal(KmDocumentEffectiveStatuses.Unclassified, resolved.Policy.EffectiveStatus);

        foreach (var subject in new[] { CsitStaffUser, CsitAdminLeaderUser, RdAUser, RdBUser })
        {
            var decision = KmDocumentAccessEvaluator.Evaluate(subject, resolved.Policy);
            Assert.False(decision.Allowed);
            Assert.Equal(KmDocumentAccessDecisionReasons.DenyUnclassifiedFailClosed, decision.ReasonCode);
        }
    }

    [Fact]
    public async Task CsitInternalData_AllowsCsitStaff_AndDeniesExternalDepartments()
    {
        var factory = new Factory();
        var eqFileId = await SeedEquipmentAttachmentAsync(factory,
            apparatusId: "SYNTH-EQ-DEV-ISO-001",
            fileName: "SYNTH-KM-ISO-chamber-spec.pdf");
        var vendorFileId = await SeedVendorFileAsync(factory,
            fileName: "SYNTH-KM-ISO-vendor-nda.pdf");

        var service = new KmDocumentAccessPolicyService(factory);
        var eqPolicy = (await service.ResolveAsync(eqFileId, 1, KmAnalysisSourceTypes.EquipmentAttachment))!.Policy;
        var vendorPolicy = (await service.ResolveAsync(vendorFileId, 1, KmAnalysisSourceTypes.VendorFile))!.Policy;

        foreach (var policy in new[] { eqPolicy, vendorPolicy })
        {
            Assert.Equal(KmDocumentAccessScopes.CsitInternal, policy.AccessScope);
            Assert.Equal(KmDocumentEffectiveStatuses.Active, policy.EffectiveStatus);

            Assert.True(KmDocumentAccessEvaluator.Evaluate(CsitStaffUser, policy).Allowed);
            Assert.True(KmDocumentAccessEvaluator.Evaluate(CsitAdminLeaderUser, policy).Allowed);

            var rdADecision = KmDocumentAccessEvaluator.Evaluate(RdAUser, policy);
            Assert.False(rdADecision.Allowed);
            Assert.Equal(KmDocumentAccessDecisionReasons.DenyExternalCsitInternal, rdADecision.ReasonCode);

            var rdBDecision = KmDocumentAccessEvaluator.Evaluate(RdBUser, policy);
            Assert.False(rdBDecision.Allowed);
            Assert.Equal(KmDocumentAccessDecisionReasons.DenyExternalCsitInternal, rdBDecision.ReasonCode);
        }
    }

    [Fact]
    public async Task PolicyUpdateAndRevocation_NotifiesKmViaExistingMetadataChangePipeline_AndInvalidatesAccess()
    {
        var factory = new Factory();
        var doc = await SeedDocumentLibraryFileAsync(factory,
            l1Name: "技術文件", l2Name: "5G", l3Name: "Small Cell",
            fileName: "SYNTH-KM-ISO-5g-smallcell.pdf", approvalBypassed: false, verifiedAnalysis: true);

        var service = new KmDocumentAccessPolicyService(factory);
        var updateResult = await service.UpdatePolicyAsync(
            AdminActor(),
            doc.DocumentId,
            new KmDocumentAccessPolicyUpdateRequest(
                KmAnalysisSourceTypes.DocumentLibraryFile,
                KmDocumentAccessScopes.SharedTechnical,
                OwningDepartment: "CSIT",
                SharedTechnicalApproved: true,
                AllowedDepartments: null,
                AllowedAccounts: null,
                Reason: "Approve 5G Small Cell shared knowledge"));

        Assert.Equal("QueuedForKmSync", updateResult.NotificationStatus);
        Assert.NotNull(updateResult.KmNotification);
        Assert.Equal(2, updateResult.Policy.PermissionVersion);
        Assert.Equal(["accessPolicy"], updateResult.KmNotification!.ChangedFields);

        await using var mock = await MockKmIngestionServer.StartAsync();
        var options = EnabledOptions();
        var worker = new KmMetadataChangeWorker(factory,
            new KmIntegrationClient(mock.Client, Options.Create(options), new TokenProvider()),
            Options.Create(options),
            NullLogger<KmMetadataChangeWorker>.Instance);
        Assert.Equal(1, await worker.ProcessBatchAsync());
        Assert.Equal(1, mock.MetadataChangeRequestCount);

        var outboundGrant = Assert.IsType<KmMetadataChangeRequest>(mock.LastMetadataChangeRequest);
        Assert.Equal(updateResult.KmNotification.ChangeId, outboundGrant.ChangeId);
        Assert.Equal(["accessPolicy"], outboundGrant.ChangedFields);
        Assert.NotNull(outboundGrant.AccessPolicy);
        Assert.Equal(KmDocumentAccessScopes.SharedTechnical, outboundGrant.AccessPolicy!.AccessScope);
        Assert.True(outboundGrant.AccessPolicy.ApprovedGrants.SharedTechnicalApproved);
        Assert.Equal(2, outboundGrant.AccessPolicy.PermissionVersion);

        // Complete the first metadata change callback so revocation can queue next revision
        var callbacks = new KmMetadataChangeCallbackService(factory, Options.Create(options));
        await callbacks.ApplyAsync(new KmMetadataChangeStatusCallback(
            "2.0", Guid.NewGuid(), outboundGrant.ChangeId, mock.JobId, "CSIT", "Completed",
            outboundGrant.SourceRevision, new KmV2CallbackTimestamps(null, DateTimeOffset.UtcNow, null), null));

        // Now revoke the policy!
        var revokeResult = await service.RevokePolicyAsync(
            AdminActor(),
            doc.DocumentId,
            new KmDocumentAccessPolicyRevokeRequest(
                KmAnalysisSourceTypes.DocumentLibraryFile,
                "Revoked due to security classification review"));

        Assert.Equal("QueuedForKmSync", revokeResult.NotificationStatus);
        Assert.NotNull(revokeResult.KmNotification);
        Assert.Equal(3, revokeResult.Policy.PermissionVersion);
        Assert.True(revokeResult.Policy.IsRevoked);
        Assert.Equal(KmDocumentEffectiveStatuses.Revoked, revokeResult.Policy.EffectiveStatus);
        Assert.Equal(KmDocumentPublicationStatuses.Revoked, revokeResult.Policy.PublicationStatus);
        Assert.False(revokeResult.Policy.ApprovedGrants.SharedTechnicalApproved);
        Assert.Equal(["accessPolicy", "accessPolicy.revoked"], revokeResult.KmNotification!.ChangedFields);

        // Revoked policy denies ALL subjects including CSIT Admin!
        foreach (var subject in new[] { CsitStaffUser, CsitAdminLeaderUser, RdAUser, RdBUser })
        {
            var decision = KmDocumentAccessEvaluator.Evaluate(subject, revokeResult.Policy);
            Assert.False(decision.Allowed);
            Assert.Equal(KmDocumentAccessDecisionReasons.DenyPolicyRevoked, decision.ReasonCode);
        }

        // Dispatch revocation notification to KM
        Assert.Equal(1, await worker.ProcessBatchAsync());
        Assert.Equal(2, mock.MetadataChangeRequestCount);
        var outboundRevoke = Assert.IsType<KmMetadataChangeRequest>(mock.LastMetadataChangeRequest);
        Assert.NotNull(outboundRevoke.AccessPolicy);
        Assert.True(outboundRevoke.AccessPolicy!.IsRevoked);
        Assert.Equal(3, outboundRevoke.AccessPolicy.PermissionVersion);
    }

    [Fact]
    public async Task SupersededVersionAndDeletionHold_AreDeniedFailClosed()
    {
        var factory = new Factory();
        var docId = Guid.NewGuid();
        var reportV1 = await SeedTestReportAsync(factory, "RD-A", "SYNTH-KM-ISO-rep-v1.pdf",
            approvalBypassed: false, fixedDocumentId: docId, versionNo: 1, isFinal: false);
        _ = await SeedTestReportAsync(factory, "RD-A", "SYNTH-KM-ISO-rep-v2.pdf",
            approvalBypassed: false, fixedDocumentId: docId, versionNo: 2, isFinal: true,
            existingRecordId: reportV1.RecordId);

        var service = new KmDocumentAccessPolicyService(factory);
        var v1Policy = (await service.ResolveAsync(docId, 1, KmAnalysisSourceTypes.TestReport))!.Policy;
        var v2Policy = (await service.ResolveAsync(docId, 2, KmAnalysisSourceTypes.TestReport))!.Policy;

        Assert.False(v1Policy.IsCurrentVersion);
        Assert.Equal(2, v1Policy.CurrentVersion);
        Assert.Equal(KmDocumentEffectiveStatuses.Superseded, v1Policy.EffectiveStatus);
        Assert.Equal(KmDocumentPublicationStatuses.Superseded, v1Policy.PublicationStatus);

        var v1Decision = KmDocumentAccessEvaluator.Evaluate(RdAUser, v1Policy);
        Assert.False(v1Decision.Allowed);
        Assert.Equal(KmDocumentAccessDecisionReasons.DenyVersionSuperseded, v1Decision.ReasonCode);

        Assert.True(v2Policy.IsCurrentVersion);
        Assert.True(KmDocumentAccessEvaluator.Evaluate(RdAUser, v2Policy).Allowed);

        // Place verification case deletion hold -> v2 immediately becomes Revoked!
        await using (var db = factory.CreateDbContext())
        {
            var hold = VerificationCaseDeletionJob.Prepare(Guid.NewGuid(), reportV1.RecordId,
                "admin", "Approved deletion", DateTime.UtcNow);
            hold.MarkLocalReady(DateTime.UtcNow);
            db.VerificationCaseDeletionJobs.Add(hold);
            await db.SaveChangesAsync();
        }

        var heldPolicy = (await service.ResolveAsync(docId, 2, KmAnalysisSourceTypes.TestReport))!.Policy;
        Assert.True(heldPolicy.IsRevoked);
        Assert.Equal(KmDocumentEffectiveStatuses.Revoked, heldPolicy.EffectiveStatus);
        Assert.Equal(KmDocumentPublicationStatuses.Revoked, heldPolicy.PublicationStatus);
        Assert.False(KmDocumentAccessEvaluator.Evaluate(RdAUser, heldPolicy).Allowed);
    }

    [Fact]
    public async Task IdentityStatusEndpoint_DetectsDisabledAccountsAndStaleTokenVersions()
    {
        var factory = new Factory();
        var subActive = RdAUser.Subject;
        var subRevoked = Guid.NewGuid();
        var subUnknown = Guid.NewGuid();

        await using (var db = factory.CreateDbContext())
        {
            db.Users.Add(new AppUser
            {
                Id = Guid.NewGuid(), IdentityUserId = subActive,
                Account = "synth_rda_eng", DisplayName = "RD-A Engineer",
                Department = "RD-A", Email = "rda@askey.com"
            });
            db.Users.Add(new AppUser
            {
                Id = Guid.NewGuid(), IdentityUserId = subRevoked,
                Account = "synth_revoked_eng", DisplayName = "Revoked Engineer",
                Department = "RD-A", Email = "revoked@askey.com"
            });
            await db.SaveChangesAsync();
        }

        var lookup = new StubIdentityLookup(new Dictionary<Guid, SharedIdentitySubjectSnapshot>
        {
            [subActive] = new(SharedIdentityLookupOutcome.Active, "synth_rda_eng", "RD-A",
                "RdApplicant", IsAccountActive: true, SecurityVersion: 2, AuthorizationVersion: 5),
            [subRevoked] = new(SharedIdentityLookupOutcome.InactiveOrNotFound, null, null,
                null, IsAccountActive: false, SecurityVersion: null, AuthorizationVersion: null)
        });
        var identityService = new KmIdentityAccessService(factory, lookup);
        var policyService = new KmDocumentAccessPolicyService(factory);
        var controller = new KmDocumentAccessController(policyService, identityService)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        // Active user status
        var activeRes = Assert.IsType<OkObjectResult>(await controller.GetIdentityAccessStatus(subActive));
        var activePayload = Assert.IsType<KmIdentityAccessStatusResponse>(activeRes.Value);
        Assert.True(activePayload.IsActive);
        Assert.Equal("RD-A", activePayload.Department);
        Assert.Equal(SystemAuthorization.AccessScopes.RdApplicant, activePayload.AccessScope);
        Assert.False(activePayload.IsCsitInternal);
        Assert.Equal(5, activePayload.AuthorizationVersion);
        Assert.Equal("no-store", controller.Response.Headers.CacheControl);

        // Stale token (authorizationVersion 3 vs live 5) MUST be denied!
        var staleSubject = RdAUser with
        {
            TokenAuthorizationVersion = 3,
            LiveAuthorizationVersion = activePayload.AuthorizationVersion
        };
        var report = await SeedTestReportAsync(factory, "RD-A", "SYNTH-KM-ISO-stale-check.pdf", false);
        var reportPolicy = (await policyService.ResolveAsync(report.DocumentId, 1, KmAnalysisSourceTypes.TestReport))!.Policy;
        var staleDecision = KmDocumentAccessEvaluator.Evaluate(staleSubject, reportPolicy);
        Assert.False(staleDecision.Allowed);
        Assert.Equal(KmDocumentAccessDecisionReasons.DenyIdentityVersionStale, staleDecision.ReasonCode);

        // Revoked user returns IsActive=false so KM immediately drops cached session
        var revokedRes = Assert.IsType<OkObjectResult>(await controller.GetIdentityAccessStatus(subRevoked));
        var revokedPayload = Assert.IsType<KmIdentityAccessStatusResponse>(revokedRes.Value);
        Assert.False(revokedPayload.IsActive);
        Assert.False(KmDocumentAccessEvaluator.Evaluate(
            new KmIdentityAccessSubject(subRevoked, revokedPayload.Account, revokedPayload.Department,
                revokedPayload.AccessScope, false, false, revokedPayload.IsActive),
            reportPolicy).Allowed);

        // Unknown user returns 404
        Assert.IsType<NotFoundResult>(await controller.GetIdentityAccessStatus(subUnknown));
    }

    [Fact]
    public async Task ControllerEnforcesScopeNoStorePort7444AllowlistAndIsolatedDevResourceGuard()
    {
        var controllerType = typeof(KmDocumentAccessController);
        Assert.Contains(controllerType.GetCustomAttributes<AuthorizeAttribute>(), x =>
            x.Policy == KmIntegrationAuthorization.DocumentReadPolicy);
        var cache = Assert.Single(controllerType.GetCustomAttributes<ResponseCacheAttribute>());
        Assert.True(cache.NoStore);

        var docPath = $"/api/integrations/km/v2/documents/{Guid.NewGuid():D}/access-policy";
        var idPath = $"/api/integrations/km/v2/identities/{Guid.NewGuid():D}/access-status";
        Assert.True(DevKmServiceIngress.IsAllowed(Port7444Context("GET", docPath)));
        Assert.True(DevKmServiceIngress.IsAllowed(Port7444Context("GET", idPath)));
        Assert.False(DevKmServiceIngress.IsAllowed(Port7444Context("POST", docPath)));
        Assert.False(DevKmServiceIngress.IsAllowed(Port7444Context("GET", "/api/integrations/km/v2/identities")));
        Assert.False(DevKmServiceIngress.IsAllowed(Port7444Context("GET", docPath + "/extra")));

        // Verify Isolated DEV guard blocks real docs and allows authorized synthetic docs
        var factory = new Factory();
        var synthDoc = await SeedEquipmentAttachmentAsync(factory, "SYNTH-EQ-DEV-ISO-001", "SYNTH-KM-ISO-allowed.pdf");
        var realDoc = await SeedEquipmentAttachmentAsync(factory, "A20261116000001", "real-production-spec.pdf");

        var isoOptions = Options.Create(new KmIsolatedDevOptions
        {
            Enabled = true,
            BaseUrl = "https://km-dev-da40.duckdns.org:28443/",
            Authority = "https://csit-identity-dev.duckdns.org:7443/",
            ClientId = KmIntegrationAuthorization.IsolatedCsitToKmClientId,
            TokenEndpoint = "https://csit-identity-dev.duckdns.org:7443/connect/token",
            Audience = KmIntegrationAuthorization.IsolatedKmAudience,
            Scope = "km.ingestion.submit",
            ClientSecretFile = Path.Combine(Path.GetTempPath(), "iso-secret.txt"),
            SyntheticFilter = new KmIsolatedSyntheticFilterOptions
            {
                FileNamePrefixes = ["SYNTH-KM-ISO-"],
                EquipmentIdPrefixes = ["SYNTH-EQ-"],
                AllowedDocumentIds = [synthDoc],
                AllowedEquipmentIds = ["SYNTH-EQ-DEV-ISO-001"]
            }
        });
        var authOptions = Options.Create(new KmIntegrationAuthOptions
        {
            AllowIsolatedClient = true,
            IsolatedClientId = KmIntegrationAuthorization.IsolatedDevKmClientId
        });
        var router = new KmIsolatedDevDispatchRouter(
            isoOptions,
            Options.Create(new KmIntegrationOptions { BaseUrl = "https://km-dev-da40.duckdns.org:3030/" }),
            Options.Create(new KmIntegrationM2MOptions()),
            new UnavailableKmIsolatedDevAccessTokenProvider(),
            new UnavailableKmIsolatedDevAccessTokenProvider());
        var guard = new KmIsolatedDevResourceGuard(isoOptions, authOptions, router, factory);

        var isoCaller = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("client_id", KmIntegrationAuthorization.IsolatedDevKmClientId)
        ], "Bearer"));

        var controller = new KmDocumentAccessController(
            new KmDocumentAccessPolicyService(factory),
            new KmIdentityAccessService(factory, new StubIdentityLookup([])),
            guard)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = isoCaller }
            }
        };

        var allowed = await controller.GetDocumentAccessPolicy(synthDoc, 1, KmAnalysisSourceTypes.EquipmentAttachment);
        Assert.IsType<OkObjectResult>(allowed);

        var forbidden = await controller.GetDocumentAccessPolicy(realDoc, 1, KmAnalysisSourceTypes.EquipmentAttachment);
        var status = Assert.IsType<ObjectResult>(forbidden);
        Assert.Equal(StatusCodes.Status403Forbidden, status.StatusCode);
    }

    [Fact]
    public async Task UnknownScopeLlmDerivedUnapprovedSharedAndUnavailableIdentity_AllFailClosed()
    {
        var now = DateTimeOffset.UtcNow;
        var basePolicy = KmDocumentAccessPolicy.Create(
            Guid.NewGuid(), 1, KmAnalysisSourceTypes.DocumentLibraryFile, Guid.NewGuid(),
            "CSIT", KmDocumentAccessScopes.SharedTechnical,
            new KmDocumentApprovedGrants(true, [], []),
            2, KmDocumentEffectiveStatuses.Active, false, null, true, 1,
            KmDocumentPublicationStatuses.Published, KmV2ApprovalModes.Approved, now);

        // Unknown accessScope -> DENY_UNKNOWN_SCOPE
        var unknownScope = basePolicy with { AccessScope = "PublicAll" };
        var unknownDecision = KmDocumentAccessEvaluator.Evaluate(CsitAdminLeaderUser, unknownScope);
        Assert.False(unknownDecision.Allowed);
        Assert.Equal(KmDocumentAccessDecisionReasons.DenyUnknownScope, unknownDecision.ReasonCode);

        // LLM-derived flag -> DENY_UNCLASSIFIED_FAIL_CLOSED
        var llmDerived = basePolicy with { DerivedFromLlm = true };
        var llmDecision = KmDocumentAccessEvaluator.Evaluate(CsitAdminLeaderUser, llmDerived);
        Assert.False(llmDecision.Allowed);
        Assert.Equal(KmDocumentAccessDecisionReasons.DenyUnclassifiedFailClosed, llmDecision.ReasonCode);

        // SharedTechnical without explicit sharedTechnicalApproved=true -> DENY
        var unapprovedShared = basePolicy with
        {
            ApprovedGrants = new KmDocumentApprovedGrants(false, [], [])
        };
        var unapprovedDecision = KmDocumentAccessEvaluator.Evaluate(RdAUser, unapprovedShared);
        Assert.False(unapprovedDecision.Allowed);
        Assert.Equal(KmDocumentAccessDecisionReasons.DenyUnclassifiedFailClosed, unapprovedDecision.ReasonCode);

        // Shared Identity authority unavailable -> 503 ServiceUnavailable
        var factory = new Factory();
        var unavailableLookup = new StubIdentityLookup(new Dictionary<Guid, SharedIdentitySubjectSnapshot>
        {
            [RdAUser.Subject] = new(SharedIdentityLookupOutcome.Unavailable, null, null, null, false, null, null)
        });
        var controller = new KmDocumentAccessController(
            new KmDocumentAccessPolicyService(factory),
            new KmIdentityAccessService(factory, unavailableLookup))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var result = await controller.GetIdentityAccessStatus(RdAUser.Subject);
        var unavailable = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, unavailable.StatusCode);
    }

    [Fact]
    public async Task TestReport_DeliberateCrossDepartmentAndAccountGrants_StillDeniedAndCannotBeConfiguredOrTransferred()
    {
        var factory = new Factory();
        var report = await SeedTestReportAsync(factory,
            applicantDepartment: "RD-A",
            fileName: "SYNTH-KM-ISO-rda-strict-report.pdf",
            approvalBypassed: true);
        var service = new KmDocumentAccessPolicyService(factory);
        var basePolicy = (await service.ResolveAsync(report.DocumentId, 1, KmAnalysisSourceTypes.TestReport))!.Policy;

        // 1. Evaluator MUST ignore deliberate cross-department and account grants on TestReport
        var forgedPolicyWithGrants = basePolicy with
        {
            ApprovedGrants = new KmDocumentApprovedGrants(
                SharedTechnicalApproved: false,
                Departments: ["RD-B", "DA40"],
                Accounts: ["synth_rdb_eng", "synth_csit_admin", "synth_csit_staff"])
        };

        Assert.True(KmDocumentAccessEvaluator.Evaluate(RdAUser, forgedPolicyWithGrants).Allowed);

        foreach (var unauthorized in new[] { RdBUser, CsitStaffUser, CsitAdminLeaderUser })
        {
            var decision = KmDocumentAccessEvaluator.Evaluate(unauthorized, forgedPolicyWithGrants);
            Assert.False(decision.Allowed);
            Assert.Equal(KmDocumentAccessDecisionReasons.DenyCrossDepartmentIsolation, decision.ReasonCode);
        }

        // 2. Service validation MUST reject cross-department grants, account grants, scope escalation, and dept transfer
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdatePolicyAsync(
            AdminActor(), report.DocumentId,
            new KmDocumentAccessPolicyUpdateRequest(
                KmAnalysisSourceTypes.TestReport, KmDocumentAccessScopes.DepartmentExclusive,
                OwningDepartment: "RD-A", SharedTechnicalApproved: false,
                AllowedDepartments: ["RD-B"], AllowedAccounts: null, Reason: "Attempt cross-dept grant")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdatePolicyAsync(
            AdminActor(), report.DocumentId,
            new KmDocumentAccessPolicyUpdateRequest(
                KmAnalysisSourceTypes.TestReport, KmDocumentAccessScopes.DepartmentExclusive,
                OwningDepartment: "RD-A", SharedTechnicalApproved: false,
                AllowedDepartments: null, AllowedAccounts: ["synth_rdb_eng"], Reason: "Attempt account grant")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdatePolicyAsync(
            AdminActor(), report.DocumentId,
            new KmDocumentAccessPolicyUpdateRequest(
                KmAnalysisSourceTypes.TestReport, KmDocumentAccessScopes.DepartmentExclusive,
                OwningDepartment: "RD-B", SharedTechnicalApproved: false,
                AllowedDepartments: null, AllowedAccounts: null, Reason: "Attempt dept transfer")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdatePolicyAsync(
            AdminActor(), report.DocumentId,
            new KmDocumentAccessPolicyUpdateRequest(
                KmAnalysisSourceTypes.TestReport, KmDocumentAccessScopes.CsitInternal,
                OwningDepartment: "CSIT", SharedTechnicalApproved: false,
                AllowedDepartments: null, AllowedAccounts: null, Reason: "Attempt CsitInternal override")));

        // Missing business owningDepartment cannot be assigned via ACL override either
        var missingDeptReport = await SeedTestReportAsync(factory,
            applicantDepartment: null,
            fileName: "SYNTH-KM-ISO-no-dept-report.pdf",
            approvalBypassed: false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdatePolicyAsync(
            AdminActor(), missingDeptReport.DocumentId,
            new KmDocumentAccessPolicyUpdateRequest(
                KmAnalysisSourceTypes.TestReport, KmDocumentAccessScopes.DepartmentExclusive,
                OwningDepartment: "RD-B", SharedTechnicalApproved: false,
                AllowedDepartments: null, AllowedAccounts: null, Reason: "Attempt assign missing dept")));

        // 3. Defense in depth: even a tampered/legacy stored audit row cannot transfer owningDepartment or inject grants
        await using (var db = factory.CreateDbContext())
        {
            db.ApprovalAuditEvents.Add(ApprovalAuditEvent.Create(
                report.DocumentId,
                KmAnalysisSourceTypes.TestReport,
                KmDocumentAccessPolicySchema.AuditModuleCode,
                ApprovalAuditActions.DocumentAccessPolicyUpdated,
                "legacy_actor",
                DateTime.UtcNow,
                null, null, "tampered", attempt: 2,
                details: """{"accessScope":"DepartmentExclusive","owningDepartment":"RD-B","sharedTechnicalApproved":false,"allowedDepartments":["RD-B"],"allowedAccounts":["synth_rdb_eng"],"isRevoked":false,"revokedAt":null}"""));
            await db.SaveChangesAsync();
        }

        var resolvedAfterTamper = (await service.ResolveAsync(report.DocumentId, 1, KmAnalysisSourceTypes.TestReport))!.Policy;
        Assert.Equal("RD-A", resolvedAfterTamper.OwningDepartment);
        Assert.Empty(resolvedAfterTamper.ApprovedGrants.Departments);
        Assert.Empty(resolvedAfterTamper.ApprovedGrants.Accounts);
        Assert.False(KmDocumentAccessEvaluator.Evaluate(RdBUser, resolvedAfterTamper).Allowed);
        Assert.True(KmDocumentAccessEvaluator.Evaluate(RdAUser, resolvedAfterTamper).Allowed);
    }

    [Fact]
    public async Task CsitInternal_DeliberateExternalGrants_StillDeniedAndCannotBeConfigured()
    {
        var factory = new Factory();
        var eqFileId = await SeedEquipmentAttachmentAsync(factory,
            apparatusId: "SYNTH-EQ-DEV-ISO-001",
            fileName: "SYNTH-KM-ISO-internal-strict.pdf");
        var libDoc = await SeedDocumentLibraryFileAsync(factory,
            l1Name: "技術文件", l2Name: "LTE", l3Name: "Core",
            fileName: "SYNTH-KM-ISO-internal-doc.pdf", approvalBypassed: false, verifiedAnalysis: false);

        var service = new KmDocumentAccessPolicyService(factory);
        var eqPolicy = (await service.ResolveAsync(eqFileId, 1, KmAnalysisSourceTypes.EquipmentAttachment))!.Policy;

        // 1. Evaluator MUST deny external departments/accounts even if grants are deliberately injected on CsitInternal
        var forgedCsitInternal = eqPolicy with
        {
            ApprovedGrants = new KmDocumentApprovedGrants(
                SharedTechnicalApproved: false,
                Departments: ["RD-A", "RD-B"],
                Accounts: ["synth_rda_eng", "synth_rdb_eng"])
        };

        Assert.True(KmDocumentAccessEvaluator.Evaluate(CsitStaffUser, forgedCsitInternal).Allowed);
        Assert.True(KmDocumentAccessEvaluator.Evaluate(CsitAdminLeaderUser, forgedCsitInternal).Allowed);

        foreach (var external in new[] { RdAUser, RdBUser })
        {
            var decision = KmDocumentAccessEvaluator.Evaluate(external, forgedCsitInternal);
            Assert.False(decision.Allowed);
            Assert.Equal(KmDocumentAccessDecisionReasons.DenyExternalCsitInternal, decision.ReasonCode);
        }

        // 2. Service validation MUST reject CsitInternal with any extra department or account grants
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdatePolicyAsync(
            AdminActor(), eqFileId,
            new KmDocumentAccessPolicyUpdateRequest(
                KmAnalysisSourceTypes.EquipmentAttachment, KmDocumentAccessScopes.CsitInternal,
                OwningDepartment: "CSIT", SharedTechnicalApproved: false,
                AllowedDepartments: ["RD-A"], AllowedAccounts: null, Reason: "Attempt external dept grant on CsitInternal")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdatePolicyAsync(
            AdminActor(), libDoc.DocumentId,
            new KmDocumentAccessPolicyUpdateRequest(
                KmAnalysisSourceTypes.DocumentLibraryFile, KmDocumentAccessScopes.CsitInternal,
                OwningDepartment: "CSIT", SharedTechnicalApproved: false,
                AllowedDepartments: null, AllowedAccounts: ["synth_rda_eng"], Reason: "Attempt external account grant on CsitInternal")));

        // 3. Defense in depth: tampered/legacy stored audit row with grants on CsitInternal is stripped on read
        await using (var db = factory.CreateDbContext())
        {
            db.ApprovalAuditEvents.Add(ApprovalAuditEvent.Create(
                libDoc.DocumentId,
                KmAnalysisSourceTypes.DocumentLibraryFile,
                KmDocumentAccessPolicySchema.AuditModuleCode,
                ApprovalAuditActions.DocumentAccessPolicyUpdated,
                "legacy_actor",
                DateTime.UtcNow,
                null, null, "tampered", attempt: 2,
                details: """{"accessScope":"CsitInternal","owningDepartment":"CSIT","sharedTechnicalApproved":false,"allowedDepartments":["RD-A"],"allowedAccounts":["synth_rda_eng"],"isRevoked":false,"revokedAt":null}"""));
            await db.SaveChangesAsync();
        }

        var resolvedInternal = (await service.ResolveAsync(libDoc.DocumentId, 1, KmAnalysisSourceTypes.DocumentLibraryFile))!.Policy;
        Assert.Equal(KmDocumentAccessScopes.CsitInternal, resolvedInternal.AccessScope);
        Assert.Empty(resolvedInternal.ApprovedGrants.Departments);
        Assert.Empty(resolvedInternal.ApprovedGrants.Accounts);
        Assert.False(KmDocumentAccessEvaluator.Evaluate(RdAUser, resolvedInternal).Allowed);
        Assert.True(KmDocumentAccessEvaluator.Evaluate(CsitStaffUser, resolvedInternal).Allowed);

        // 4. Proper sharing path: explicitly reclassify approved technical doc as SharedTechnical
        var shared = await service.UpdatePolicyAsync(
            AdminActor(), libDoc.DocumentId,
            new KmDocumentAccessPolicyUpdateRequest(
                KmAnalysisSourceTypes.DocumentLibraryFile, KmDocumentAccessScopes.SharedTechnical,
                OwningDepartment: "CSIT", SharedTechnicalApproved: true,
                AllowedDepartments: null, AllowedAccounts: null, Reason: "Explicitly approved for SharedTechnical"));
        Assert.True(KmDocumentAccessEvaluator.Evaluate(RdAUser, shared.Policy).Allowed);
        Assert.True(KmDocumentAccessEvaluator.Evaluate(RdBUser, shared.Policy).Allowed);
        Assert.True(KmDocumentAccessEvaluator.Evaluate(CsitStaffUser, shared.Policy).Allowed);
    }

    private static DefaultHttpContext Port7444Context(string method, string path)
    {
        var context = new DefaultHttpContext();
        context.Connection.LocalPort = DevKmServiceIngress.Port;
        context.Request.Method = method;
        context.Request.Path = path;
        return context;
    }

    private static ClaimsPrincipal AdminActor() => new(new ClaimsIdentity(
    [
        new Claim("account", "synth_csit_admin"),
        new Claim(ClaimTypes.NameIdentifier, "synth_csit_admin"),
        new Claim(ClaimTypes.Role, "Admin"),
        new Claim(SystemAuthorization.AccessScopeClaim, SystemAuthorization.AccessScopes.CsitStaff)
    ], "TestAuth"));

    private static KmIntegrationOptions EnabledOptions() => new()
    {
        Enabled = true,
        BaseUrl = "https://mock-km.test/",
        ServiceBaseUrl = "https://csit-dev-da40.duckdns.org:7444/",
        TimeoutSeconds = 5,
        LeaseSeconds = 60,
        MaxRetryCount = 3,
        RetryScheduleSeconds = [1, 2, 3]
    };

    private static async Task<DocumentLibraryFile> SeedDocumentLibraryFileAsync(
        Factory factory,
        string l1Name, string l2Name, string l3Name,
        string fileName,
        bool approvalBypassed,
        bool verifiedAnalysis)
    {
        var now = DateTime.UtcNow;
        var l1 = new DocumentFolder { Id = Guid.NewGuid(), Level = 1, Name = l1Name, CreatedAt = now, UpdatedAt = now };
        var l2 = new DocumentFolder { Id = Guid.NewGuid(), ParentId = l1.Id, Level = 2, Name = l2Name, CreatedAt = now, UpdatedAt = now };
        var l3 = new DocumentFolder { Id = Guid.NewGuid(), ParentId = l2.Id, Level = 3, Name = l3Name, CreatedAt = now, UpdatedAt = now };
        var file = new DocumentLibraryFile
        {
            Id = Guid.NewGuid(), DocumentId = Guid.NewGuid(), Version = 1, FolderId = l3.Id,
            OriginalFileName = fileName, StandardFileName = $"DOC-{Guid.NewGuid():N}-{fileName}",
            ContentType = "application/pdf", UploadedBy = "synth_csit_staff", UploadedAt = now,
            FileSize = 128, Sha256 = ShaA, RelativePath = fileName, StorageArea = DocumentStorageAreas.Library
        };
        var job = new DocumentProcessingJob
        {
            Id = Guid.NewGuid(), DocumentFileId = file.Id, Status = DocumentProcessingStatuses.Completed,
            CreatedAt = now, UpdatedAt = now, KmCompletedAt = now,
            MetadataJson = "{}", ArchiveStatus = DocumentArchiveStatuses.Completed,
            ArchiveSha256 = ShaA, ArchivedAt = now
        };
        await using var db = factory.CreateDbContext();
        db.DocumentFolders.AddRange(l1, l2, l3);
        db.DocumentLibraryFiles.Add(file);
        db.DocumentProcessingJobs.Add(job);
        if (approvalBypassed)
        {
            db.ApprovalAuditEvents.Add(ApprovalAuditEvent.Create(
                file.Id, "document-library", "document-library",
                ApprovalAuditActions.ApprovalBypassed, "synth_csit_admin", now, null, null));
        }
        else
        {
            var sub = PendingSubmission.Create(
                file.Id, $"doc-{file.Id:N}", "document-library", "document-library",
                "synth_csit_staff", "DA40", Guid.NewGuid(), "TEAM-1",
                "DocumentLibraryFile", file.Id.ToString("N"), fileName,
                new StagedFileMetadata(fileName, "application/pdf", 128, ShaA, "stage/key"), now);
            sub.Approve("synth_csit_admin", now);
            var commitLease = Guid.NewGuid();
            sub.StartCommit(commitLease, now, TimeSpan.FromMinutes(1));
            sub.Commit(commitLease, file.Id.ToString("N"), now);
            db.PendingSubmissions.Add(sub);
        }

        if (verifiedAnalysis)
        {
            var outbox = KmIntegrationOutbox.ForDocumentLibraryFile(file, job, now);
            var lease = Guid.NewGuid();
            outbox.Claim(lease, now, TimeSpan.FromMinutes(1));
            outbox.Sent(lease, $"KM-ING-{Guid.NewGuid():N}", now);
            outbox.CallbackCompleted(now);
            var callbackId = Guid.NewGuid();
            db.KmIntegrationOutbox.Add(outbox);
            db.KmAnalysisCallbackReceipts.Add(new KmAnalysisCallbackReceipt
            {
                CallbackId = callbackId, OutboxId = outbox.Id, Endpoint = "test",
                Status = "Completed", PayloadSha256 = ShaB, ReceivedAt = now
            });
            var analysis = KmDocumentAnalysisResult.Create(Guid.NewGuid(), callbackId, outbox,
                KmAnalysisSourceTypes.DocumentLibraryFile, file.Id, file.DocumentId, 1, outbox.Id,
                outbox.KmJobId!, ShaA, "2.0", "{}", now, now, now, 1, ShaB);
            analysis.Review(KmAnalysisReviewStatuses.Verified, null, "Verified", "synth_csit_admin", now);
            db.KmDocumentAnalysisResults.Add(analysis);
        }

        await db.SaveChangesAsync();
        return file;
    }

    private static async Task<ModuleCaseFile> SeedTestReportAsync(
        Factory factory,
        string? applicantDepartment,
        string fileName,
        bool approvalBypassed,
        Guid? fixedDocumentId = null,
        int versionNo = 1,
        bool isFinal = true,
        Guid? existingRecordId = null)
    {
        var now = DateTime.UtcNow;
        await using var db = factory.CreateDbContext();
        Guid recordId;
        if (existingRecordId.HasValue)
        {
            recordId = existingRecordId.Value;
        }
        else
        {
            var module = new ModuleEntity
            {
                Id = Guid.NewGuid(), Code = "verification", Name = "Verification",
                DisplayName = "Verification", RoutePrefix = "/verification",
                IsEnabled = true, CreatedAt = now, UpdatedAt = now
            };
            var record = new ModuleRecord
            {
                Id = Guid.NewGuid(), ModuleId = module.Id, RecordNo = $"VR-{Guid.NewGuid():N}"[..16],
                Name = "Synthetic Test Project", Department = "DA40",
                RequestDepartment = applicantDepartment,
                CreatedAt = now, UpdatedAt = now
            };
            db.Modules.Add(module);
            db.ModuleRecords.Add(record);
            recordId = record.Id;
        }

        var file = new ModuleCaseFile
        {
            Id = Guid.NewGuid(), RecordId = recordId, CaseNo = "CASE-1", TaskNo = "TASK-1",
            FileName = fileName, FilePath = Path.GetTempPath(), ContentType = "application/pdf",
            FileSize = 256, UploadEmp = "synth_csit_staff", CreatedAt = now, UpdatedAt = now,
            DocumentId = fixedDocumentId ?? Guid.NewGuid(), VersionNo = versionNo,
            FileKind = ModuleCaseFileKinds.TestReport,
            ReviewStatus = TestReportReviewStatuses.Approved,
            ReviewedAt = now, ReviewedBy = "synth_csit_admin",
            IsFinal = isFinal, IsRawDataExported = true, Sha256 = ShaA
        };
        db.ModuleCaseFiles.Add(file);
        if (approvalBypassed)
        {
            db.ApprovalAuditEvents.Add(ApprovalAuditEvent.Create(
                file.Id, "verification", "verification",
                ApprovalAuditActions.ApprovalBypassed, "synth_csit_admin", now, null, null));
        }
        await db.SaveChangesAsync();
        return file;
    }

    private static async Task<Guid> SeedEquipmentAttachmentAsync(
        Factory factory, string apparatusId, string fileName)
    {
        var now = DateTime.UtcNow;
        await using var db = factory.CreateDbContext();
        if (!await db.Apparatuses.AnyAsync(x => x.Id == apparatusId))
        {
            db.Apparatuses.Add(new Apparatus
            {
                Id = apparatusId, ModuleCode = "equipment", Name = "Synthetic Chamber",
                Kind = "RF", CreatedAt = now, UpdatedAt = now
            });
        }
        var file = new ApparatusFile
        {
            Id = Guid.NewGuid(), ApparatusId = apparatusId,
            FileName = fileName, OriginalFileName = fileName,
            FilePath = Path.GetTempPath(), ContentType = "application/pdf",
            FileSize = 512, CreatedAt = now, ArchiveStatus = FileArchiveStatuses.Archived,
            ArchiveUpdatedAt = now, Sha256 = ShaA
        };
        db.ApparatusFiles.Add(file);
        db.ApprovalAuditEvents.Add(ApprovalAuditEvent.Create(
            file.Id, "equipment", "equipment",
            ApprovalAuditActions.ApprovalBypassed, "synth_csit_admin", now, null, null));
        await db.SaveChangesAsync();
        return file.Id;
    }

    private static async Task<Guid> SeedVendorFileAsync(Factory factory, string fileName)
    {
        var now = DateTime.UtcNow;
        var vendor = new Vendor
        {
            Id = Guid.NewGuid(), Name = "Synth Vendor", NormalizedName = $"synth-vendor-{Guid.NewGuid():N}",
            StorageFolderName = $"vendor-{Guid.NewGuid():N}", CreatedBy = "admin", UpdatedBy = "admin",
            CreatedAt = now, UpdatedAt = now
        };
        var opId = Guid.NewGuid();
        var file = new VendorFile
        {
            Id = Guid.NewGuid(), VendorId = vendor.Id,
            OriginalFileName = fileName, StoredFileName = fileName, FolderPath = Path.GetTempPath(),
            ContentType = "application/pdf", FileSize = 512, Sha256 = ShaA,
            ArchiveStatus = FileArchiveStatuses.Archived, ArchiveUpdatedAt = now,
            UploadedBy = "admin", UploadedAt = now,
            ApprovalOperationId = opId, ApprovedBy = "admin", ApprovedAt = now
        };
        await using var db = factory.CreateDbContext();
        db.Vendors.Add(vendor);
        db.VendorFiles.Add(file);
        db.ApprovalAuditEvents.Add(ApprovalAuditEvent.Create(
            opId, "vendor", "vendor",
            ApprovalAuditActions.ApprovalBypassed, "admin", now, null, null));
        await db.SaveChangesAsync();
        return file.Id;
    }

    private sealed class StubIdentityLookup(
        Dictionary<Guid, SharedIdentitySubjectSnapshot> records) : ISharedIdentityAccessLookup
    {
        public Task<SharedIdentitySubjectSnapshot> GetSubjectAsync(
            Guid subject, CancellationToken cancellationToken = default) =>
            Task.FromResult(records.TryGetValue(subject, out var found)
                ? found
                : new SharedIdentitySubjectSnapshot(
                    SharedIdentityLookupOutcome.InactiveOrNotFound, null, null, null, false, null, null));
    }

    private sealed class TokenProvider : IKmIntegrationAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) =>
            Task.FromResult("mock-csit-token");
    }

    private sealed class Factory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> options =
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;
        public AppDbContext CreateDbContext() => new(options);
    }
}
