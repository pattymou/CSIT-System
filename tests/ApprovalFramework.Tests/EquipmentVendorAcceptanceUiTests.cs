namespace ApprovalFramework.Tests;

public sealed class EquipmentVendorAcceptanceUiTests
{
    [Fact]
    public void VendorRows_AreKeyboardClickable_AndActionsStopPropagation()
    {
        var source = Read("Components", "Pages", "VendorList.razor");
        var css = Read("Components", "Pages", "VendorList.razor.css");

        Assert.Contains("class=\"vendor-clickable-row\"", source);
        Assert.Contains("role=\"link\" tabindex=\"0\"", source);
        Assert.Contains("OpenFromKeyboard", source);
        Assert.DoesNotContain(">檢視</button>", source);
        Assert.Equal(2, Count(source, "@onclick:stopPropagation=\"true\""));
        Assert.Contains(".vendor-clickable-row:hover", css);
        Assert.Contains("cursor: pointer", css);
    }

    [Fact]
    public void VendorAttachments_UseInlineResponsiveMultiFileUploadAction()
    {
        var edit = Read("Components", "Pages", "VendorEdit.razor");
        var css = Read("Components", "Pages", "VendorEdit.razor.css");

        Assert.Contains("<InputFile OnChange=\"OnFilesSelected\" multiple", edit);
        Assert.Contains("AccumulateUploadFilesAsync", edit);
        Assert.Contains("RemoveAccumulatedUploadFileAsync", edit);
        Assert.Contains("UploadAccumulatedFilesAsync", edit);
        Assert.DoesNotContain("GetMultipleFiles(20)", edit);
        Assert.DoesNotContain("Api.UploadFilesAsync", edit);
        Assert.Contains("class=\"upload-selection-actions\"", edit);
        Assert.Contains("class=\"upload-control-footer\"", edit);
        Assert.Contains("class=\"empty-text upload-guidance\"", edit);
        Assert.Contains("@onclick=\"UploadOnlyAsync\"", edit);
        Assert.Contains("@(_saving ? \"\u4e0a\u50b3\u4e2d...\" : \"\u4e0a\u50b3\")", edit);
        Assert.DoesNotContain("\u63d0\u4ea4\u6240\u9078\u9644\u4ef6", edit);
        Assert.Contains("class=\"upload-file-item pending-upload-file\" @key=\"file.Id\"", edit);
        Assert.Contains("RemoveSelectedFileAsync(file.Id)", edit);
        Assert.Contains("class=\"table-chip-btn danger\"", edit);
        Assert.Contains("_selectedFiles.Clear()", edit);
        Assert.Contains("justify-content: flex-end", css);
        Assert.Contains(".upload-control-footer", css);
        Assert.Contains("justify-content: space-between", css);
        Assert.Contains("flex-wrap: wrap", css);
        Assert.Contains(".pending-upload-actions", css);
        Assert.Contains("@media (max-width: 600px)", css);
    }

    [Fact]
    public void VendorAttachmentTable_ShowsUploaderAndKeepsArchiveAndKmColumns()
    {
        var table = Read("Components", "Shared", "VendorAttachmentTable.razor");
        var css = Read("Components", "Shared", "VendorAttachmentTable.razor.css");

        Assert.Contains("<th>檔案名稱</th><th>類型</th><th>上傳者</th><th>正式入庫</th><th>KM 分析</th><th>操作</th>", table);
        Assert.Equal(6, Count(table, "<th>"));
        Assert.DoesNotContain("<th>審核狀態</th>", table);
        Assert.DoesNotContain("record-status-pill", table);
        Assert.Contains("file.IsImage", table);
        Assert.Contains("PendingTypeText(upload.FileName)", table);
        Assert.Contains("Manual／Datasheet／廠商文件", table);
        Assert.Contains("Display(upload.UploadedBy)", table);
        Assert.Contains("Display(file.UploadedBy)", table);
        Assert.Contains("AttachmentStatusPresentation.Archive(file.ArchiveStatus)", table);
        Assert.Contains("AttachmentStatusPresentation.Km(file.HasKmSchedule", table);
        Assert.Contains("原因：@upload.RejectReason", table);
        Assert.Contains("href=\"/my-submissions\"", table);
        Assert.Contains("disabled=\"@(!file.CanDelete)\"", table);
        Assert.Contains("min-width: 980px", css);
        Assert.Contains("vendor-file-uploader-column", css);
        Assert.Contains("overflow-wrap: anywhere", css);
    }

    [Fact]
    public void EquipmentView_HasCompactTimestampsKmMetadataAndRealPhotoSections_WithoutDuplicateSystemPanel()
    {
        var view = Read("Components", "Pages", "ApparatusView.razor");
        var files = Read("Components", "Shared", "EquipmentFileTable.razor");
        var fileCss = Read("Components", "Shared", "EquipmentFileTable.razor.css");
        var metadata = Read("Components", "Shared", "EquipmentMetadataSummary.razor");

        Assert.DoesNotContain("歸屬／管理設定", view);
        Assert.DoesNotContain("B. 系統自動新增／維護", view);
        Assert.DoesNotContain("Equipment ID", view);
        Assert.DoesNotContain("LifecycleRecords", view);
        Assert.Contains("class=\"equipment-record-timestamps\"", view);
        Assert.Contains("建立：@DisplayDateTime(_item.CreatedAt)", view);
        Assert.Contains("更新：@DisplayDateTime(_item.UpdatedAt)", view);
        Assert.Contains("equipment-photo-gallery", view);
        Assert.Contains("src=\"@photo.ImageUrl\"", view);
        Assert.Contains("href=\"@photo.ImageUrl\"", view);
        Assert.Contains("api/assets/files/{fileId:guid}/image",
            Read("Controllers", "ApparatusController.cs"));
        Assert.Contains("設備綜合分析", metadata);
        Assert.Contains("尚無設備綜合分析", metadata);
        Assert.Contains("TechnicalSpecifications", metadata);
        Assert.Contains("TestCapabilities", metadata);
        Assert.Contains("EvidenceIds", metadata);
        Assert.Contains("/api/equipment-aggregate-analysis?", metadata);
        Assert.DoesNotContain("/api/administration/km-analysis/results?sourceType=", metadata);
        Assert.DoesNotContain("EquipmentKmMetadataProjection.Project", metadata);
        Assert.DoesNotContain("查看完整 Metadata", metadata);
        Assert.DoesNotContain("原始 JSON", metadata);
        Assert.Contains("不會自動覆寫設備主檔或預約資源能力", metadata);
        Assert.DoesNotContain("KM 正式派送目前停用", metadata);
        Assert.Contains(">下載</a>", files);
        Assert.DoesNotContain(">檢視</a>", files);
        Assert.DoesNotContain("既有檔案", files);
        Assert.Contains("AttachmentStatusPresentation.Archive", files);
        Assert.Contains("AttachmentStatusPill", files);
        Assert.Contains("<th>KM 分析</th><th>操作</th>", files);
        Assert.Contains("<th>上傳者</th>", files);
        Assert.DoesNotContain("<th>審核狀態</th>", files);
        Assert.Equal(6, Count(files, "<th>"));
        Assert.DoesNotContain("LocalDeletionText(file)", files);
        Assert.Contains("EquipmentFileDeletionPresentation.DisableDelete(file", files);
        Assert.DoesNotContain("file.DeletionError ?? file.KmError", files);
        Assert.Contains("equipment-file-uploader-column", fileCss);
    }

    [Fact]
    public void EquipmentView_PollsFileStatusAndLoadsAggregateAnalysisByManifestEndpoint()
    {
        var view = Read("Components", "Pages", "ApparatusView.razor");
        var metadata = Read("Components", "Shared", "EquipmentMetadataSummary.razor");

        Assert.Contains("@implements IAsyncDisposable", view);
        Assert.Contains("KmPollingInterval = TimeSpan.FromSeconds(5)", view);
        Assert.Contains("PeriodicTimer(KmPollingInterval)", view);
        Assert.Contains("HasPendingKmAttachments", view);
        Assert.Contains("viewVersion != _viewVersion", view);
        Assert.Contains("cancellationToken.IsCancellationRequested", view);
        Assert.Contains("GetAsync<List<ApparatusFileDto>>", view);
        Assert.Contains("/{Uri.EscapeDataString(id)}/files", view);
        Assert.Contains("_item.Files = refreshedFiles", view);
        Assert.Contains("FileStateFingerprint", view);
        Assert.Contains("ApparatusId=\"@_item.Id\"", view);
        Assert.Contains("ModuleCode=\"@_item.ModuleCode\"", view);
        Assert.Contains("HasFiles=\"@(_item.Files?.Count > 0)\"", view);
        Assert.Contains("RefreshKey=\"@FileStateFingerprint(_item.Files)\"", view);
        Assert.Contains("CancelPageWork()", view);
        Assert.Contains("public async ValueTask DisposeAsync()", view);
        Assert.DoesNotContain("var refreshed = await Api.GetAsync<ApparatusDetailDto>", view);

        Assert.Contains("protected override async Task OnParametersSetAsync()", metadata);
        Assert.Contains("Api.GetAsync<EquipmentAggregateAnalysisView>", metadata);
        Assert.Contains("/api/equipment-aggregate-analysis?", metadata);
        Assert.Contains("Uri.EscapeDataString(ApparatusId)", metadata);
        Assert.Contains("Uri.EscapeDataString(ModuleCode)", metadata);
        Assert.Contains("[Parameter] public string RefreshKey", metadata);
        Assert.Contains("{ModuleCode}:{ApparatusId}:{RefreshKey}", metadata);
        Assert.Contains("loadVersion == _loadVersion", metadata);
        Assert.Contains("分析尚未涵蓋全部文件", metadata);
        Assert.Contains("仍在等待 KM 單檔分析", metadata);
        Assert.Contains("_view.IsStale", metadata);
        Assert.DoesNotContain("RetryMissingResultsAsync", metadata);
        Assert.DoesNotContain("EquipmentKmMetadataProjection.Project", metadata);
    }

    [Fact]
    public void EquipmentEdit_UsesSingleVendorSelector_AutomaticOwnership_AndScopedViewSpacing()
    {
        var edit = Read("Components", "Pages", "ApparatusEdit.razor");
        var editCss = Read("Components", "Pages", "ApparatusEdit.razor.css");
        var view = Read("Components", "Pages", "ApparatusView.razor");
        var viewCss = Read("Components", "Pages", "ApparatusView.razor.css");
        var service = Read("Services", "Implementations", "ApparatusService.cs");

        Assert.DoesNotContain("既有廠牌文字（Brand）", edit);
        Assert.DoesNotContain("正式廠商主檔 *", edit);
        Assert.Contains("value=\"@VendorSelectionValue\" @onchange=\"OnVendorChanged\"", edit);
        Assert.Contains("<option value=\"\"></option>", edit);
        Assert.DoesNotContain("原始廠牌：", edit);
        Assert.Contains("_form.Brand = null;", edit);
        Assert.Contains("_form.Manufacturer = null;", edit);
        Assert.Contains("@bind:after=\"OnCustodianChanged\"", edit);
        Assert.Contains("@if (ShowOwnershipCorrection)", edit);
        Assert.Contains("Shared Identity 正式資料驗證", edit);
        Assert.Contains("@bind=\"_form.ConfirmOwnershipChange\"", edit);
        Assert.Contains(".equipment-ownership-confirm input { width:auto", editCss);
        Assert.Contains("Brand = moduleCode == \"equipment\" ? selectedVendor?.Name : request.Brand", service);
        Assert.Contains("設備部門或 Team 歸屬變更必須明確確認", service);
        Assert.Contains("form-actions apparatus-view-actions", view);
        Assert.Contains("margin-bottom: 20px", viewCss);
        Assert.Contains("@Display(_item.VendorName ?? _item.Brand)", view);
    }

    private static int Count(string source, string value) =>
        source.Split(value, StringSplitOptions.None).Length - 1;

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine([FindRepositoryRoot(), .. parts]));

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "SIT.DepartmentSystem.Web.csproj")))
                return current.FullName;
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
