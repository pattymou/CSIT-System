using SIT.DepartmentSystem.Web.Entities;

namespace SIT.DepartmentSystem.Web.Models.Api;

public class ApparatusListItemDto
{
    public string Id { get; set; } = "";
    public string ModuleCode { get; set; } = "equipment";
    public string? ProductsId { get; set; }
    public string Name { get; set; } = "";
    public string? Alias { get; set; }
    public string? Kind { get; set; }
    public string? Brand { get; set; }
    public Guid? VendorId { get; set; }
    public string? VendorName { get; set; }
    public string? Model { get; set; }
    public string? Number { get; set; }
    public string? ReservationStatus { get; set; }
    public bool IsVisibleToExternalUsers { get; set; }
    public string? Place { get; set; }
    public string? Custodian { get; set; }
    public string? CustodianAccount { get; set; }
    public Guid? DepartmentOptionId { get; set; }
    public string? DepartmentName { get; set; }
    public Guid? OwnerTeamOptionId { get; set; }
    public string? OwnerTeamName { get; set; }
    public string? Agent { get; set; }
    public string? Note { get; set; }
    public Guid? EnvironmentGroupDeviceId { get; set; }
    public Guid? EnvironmentGroupId { get; set; }
    public string? EnvironmentGroupName { get; set; }
    public bool? IsInEnvironment { get; set; }
    public bool IsDirectReservationLocked => IsInEnvironment == true;
}

public class ApparatusDetailDto
{
    public string Id { get; set; } = "";
    public string ModuleCode { get; set; } = "equipment";
    public string? RowVersion { get; set; }
    public string? ProductsId { get; set; }
    public string Name { get; set; } = "";
    public string? Alias { get; set; }
    public string? NameEn { get; set; }
    public string? Kind { get; set; }
    public string? PartNo { get; set; }
    public string? Manufacturer { get; set; }
    public string? ManufacturerNumber { get; set; }
    public Guid? VendorId { get; set; }
    public string? VendorName { get; set; }
    public string? Brand { get; set; }
    public string? Model { get; set; }
    public string? Number { get; set; }
    public string? ProcurementStaff { get; set; }
    public string? Imei { get; set; }
    public string? Os { get; set; }
    public string? OsVersion { get; set; }
    public DateOnly? InspectionDate { get; set; }
    public DateOnly? MaintenanceDate { get; set; }
    public string? Place { get; set; }
    public string? CostPrice { get; set; }
    public string? YearsUse { get; set; }
    public string? DaysUse { get; set; }
    public string? PriceUse { get; set; }
    public string? Custodian { get; set; }
    public string? CustodianAccount { get; set; }
    public Guid? DepartmentOptionId { get; set; }
    public string? DepartmentName { get; set; }
    public Guid? OwnerTeamOptionId { get; set; }
    public string? OwnerTeamName { get; set; }
    public string? Agent { get; set; }
    public string? ReservationStatus { get; set; }
    public bool IsVisibleToExternalUsers { get; set; }
    public string? Feature { get; set; }
    public string? Spec { get; set; }
    public string? Note { get; set; }
    public Guid? EnvironmentGroupDeviceId { get; set; }
    public Guid? EnvironmentGroupId { get; set; }
    public string? EnvironmentGroupName { get; set; }
    public bool? IsInEnvironment { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<EquipmentLifecycleRecordDto> LifecycleRecords { get; set; } = new();

    public List<ApparatusFileDto> Files { get; set; } = new();
}

public sealed class EquipmentLifecycleRecordDto
{
    public Guid ReservationId { get; set; }
    public string ReservationNo { get; set; } = string.Empty;
    public ReservationStatus Status { get; set; }
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public DateTime? BorrowedAt { get; set; }
    public DateTime? ReturnedAt { get; set; }
}

public class ApparatusUpsertRequest
{
    public string? Id { get; set; }
    public string? ModuleCode { get; set; }
    public string? RowVersion { get; set; }
    public string? ProductsId { get; set; }
    public string Name { get; set; } = "";
    public string? Alias { get; set; }
    public string? NameEn { get; set; }
    public string? Kind { get; set; }
    public string? PartNo { get; set; }
    public string? Manufacturer { get; set; }
    public string? ManufacturerNumber { get; set; }
    public Guid? VendorId { get; set; }
    public string? Brand { get; set; }
    public string? Model { get; set; }
    public string? Number { get; set; }
    public string? ProcurementStaff { get; set; }
    public string? Imei { get; set; }
    public string? Os { get; set; }
    public string? OsVersion { get; set; }
    public DateOnly? InspectionDate { get; set; }
    public DateOnly? MaintenanceDate { get; set; }
    public string? Place { get; set; }
    public string? CostPrice { get; set; }
    public string? YearsUse { get; set; }
    public string? DaysUse { get; set; }
    public string? PriceUse { get; set; }
    public string? CustodianAccount { get; set; }
    public Guid? DepartmentOptionId { get; set; }
    public Guid? OwnerTeamOptionId { get; set; }
    public bool ConfirmOwnershipChange { get; set; }
    public string? Agent { get; set; }
    public string? ReservationStatus { get; set; }
    public bool? IsVisibleToExternalUsers { get; set; }
    public string? Feature { get; set; }
    public string? Spec { get; set; }
    public string? Note { get; set; }
}

public class ApparatusFileDto
{
    public Guid Id { get; set; }
    public string ApparatusId { get; set; } = "";
    public string FileName { get; set; } = "";
    public string StoredFileName { get; set; } = "";
    public string? ContentType { get; set; }
    public long FileSize { get; set; }
    public string ImageUrl { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public bool IsImage { get; set; }
    public string? Sha256 { get; set; }
    public string? ArchiveStatus { get; set; }
    public string? ArchiveError { get; set; }
    public bool IsKmEligibleDocument { get; set; }
    public bool HasKmSchedule { get; set; }
    public int? KmVersion { get; set; }
    public bool KmEnabled { get; set; }
    public string? KmStatus { get; set; }
    public string? KmError { get; set; }
    public string? MetadataJson { get; set; }
    public string? MetadataSource { get; set; }
    public string? MetadataVersion { get; set; }
    public string? MetadataVerificationStatus { get; set; }
    public Guid? DeletionRequestId { get; set; }
    public string? DeletionStatus { get; set; }
    public string? DeletionErrorCode { get; set; }
    public string? DeletionError { get; set; }
    public bool CanDelete { get; set; }
    public bool IsFormalArchiveVerified { get; set; }
    public bool WasSupervisorApproved { get; set; }
    public string? UploadedBy { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class NewApparatusIdResponse
{
    public string Id { get; set; } = "";
}

public sealed class ApparatusOwnershipOptionsDto
{
    public List<ApparatusOwnerTeamOptionDto> Departments { get; set; } = new();
    public List<ApparatusOwnerTeamOptionDto> Teams { get; set; } = new();
    public List<ApparatusCustodianOptionDto> Users { get; set; } = new();
}

public sealed class ApparatusOwnerTeamOptionDto
{
    public Guid Id { get; set; }
    public string Value { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public sealed class ApparatusCustodianOptionDto
{
    public string Account { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Department { get; set; } = string.Empty;
    public string TeamCode { get; set; } = string.Empty;
}

public sealed class EquipmentDeletionPreviewDto
{
    public bool Exists { get; set; }
    public string EquipmentId { get; set; } = string.Empty;
    public string EquipmentName { get; set; } = string.Empty;
    public string? ProductsId { get; set; }
    public int AttachmentCount { get; set; }
    public bool HasReservationHistory { get; set; }
    public bool HasEnvironmentGroupMembership { get; set; }
    public List<string> BlockingReasons { get; set; } = [];
    public Guid? DeletionJobId { get; set; }
    public string? DeletionStatus { get; set; }
    public string? DeletionError { get; set; }
    public bool CanStart => Exists && BlockingReasons.Count == 0 && DeletionJobId is null;
    public bool IsWaiting => DeletionJobId.HasValue && DeletionStatus != EquipmentDeletionStatuses.Completed;
}

public sealed record EquipmentDeletionRequestResult(Guid RequestId, string Status,
    bool Completed, int AttachmentCount);
