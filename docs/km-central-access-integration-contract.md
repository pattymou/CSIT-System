# KM 中央使用資格與來源授權介接契約（DEV）

依據 [KM 使用資格與專區隔離原始需求](https://github.com/pattymou/KM-System/blob/54e19ea5ac38969e11aaaa8f772863c265616130/docs/KM_ACCESS_CAPABILITIES.md)、本版 CSIT／Shared Identity 實作及後續 KM DEV 中央授權政策。本文件描述 DEV 介接，不代表真實登入驗收已完成。

## 系統資格與角色

Shared Identity 使用原有 `SystemAccess`、`SystemRole`、`UserSystemRole`，以 `SystemCode=CSIT` 與 `SystemCode=KM` 分別管理。停用共用帳號會拒絕兩系統登入；單獨撤銷 KM 不會授予或撤銷 CSIT 資格。KM role 僅使用目前 KM Control 實作接受的 `User`、`Admin`。目前 KM Control **沒有 Editor role**，不得自行寫入該角色。CSIT Admin 不會自動成為 KM Admin；RD 取得 KM 資格也不會啟用 CSIT。

共用帳號管理頁可分別設定 CSIT 使用資格與 KM User／Admin／撤銷。KM 管理寫入需 CSIT 帳號管理 M2M token、具現行 CSIT Admin 的 actor、不同於 actor 的目標帳號及 correlation ID。CSIT Team Leader 不可管理 KM。CSIT 資格關閉時保留已核實的 `CsitStaff`／`RdApplicant` 身分類別，供 KM 分類；CSIT OIDC policy 仍要求啟用的 CSIT 資格。

Shared Identity 仍保留尚無 KM 中央紀錄時的舊 `km-dev` OIDC 相容路徑；這條路徑本身不授予 KM 使用資格。依本次 KM DEV `d9eecbcef75455614eb09792a5ed37090bdd0d39` 的中央授權與環境政策，KM 端須以當前中央 KM Access 決定准入，不再要求個別 DA40／TEST Grant，亦不遷移原 37 個 KM 本地帳號。顯式 `Disabled` 在 Shared Identity 入口即拒絕；KM 的既有 Session 仍須逐次核對中央狀態與版本。不得批量授予全部 CSIT 帳號。

## OIDC

原 `km-dev` confidential client、secret、audience、`(iss,sub)`、Authorization Code + PKCE S256、scope `openid profile email`、登入回呼 `https://km-dev-da40.duckdns.org:3030/oidc/callback` 及登出回呼 `https://km-dev-da40.duckdns.org:3030/oidc/logout/callback` 維持。原有六個權威身分 claim：`account`、`department`、`csit_roles`、`security_version`、`authorization_version`、`data_access_level` 維持在 ID Token；顯式 KM 資格另有 `km_role` 與 `km_authorization_version`。KM-only 帳號的 `authorization_version` 是 KM 版本，雙資格帳號的舊欄位仍是 CSIT 版本；KM 應同時驗證 `km_authorization_version`。`csit_roles` 是身分類別，不代表 CSIT Access 啟用。不得依帳號名稱、Email 或部門文字推導分類。

共用帳號停用／恢復、部門變更會更新 `security_version`；CSIT 或 KM 資格與角色變更會更新各自 `authorization_version`。Shared Identity 原始登入 Cookie 保存兩套版本並逐次與權威來源比對；不符、帳號停用或來源不可用時拒絕 Cookie，不替舊 Cookie 換發新權限。更新後既有 Cookie 缺少 KM 版本欄位會要求重新登入。

## 身分狀態與中央管理 API

| 介接 | 授權 | 回應／錯誤 |
|---|---|---|
| `GET https://csit-identity-dev.duckdns.org:7443/internal/km/access-status/{subject}` | HTTPS Basic，僅原 `km-dev` 或 CSIT OIDC confidential client；`Cache-Control: no-store` | `subject`, `account`, `department`, `identityCategory`, `csitAccessActive`, `csitRoles`, `kmAccessStatus`, `kmRole`, `isActive`, `securityVersion`, `kmAuthorizationVersion`, `csitAuthorizationVersion`, `checkedAtUtc`；未知 ID 404、憑證不符 401、非 HTTPS 400。`NotConfigured` 並非 KM 授權。 |
| `PUT /internal/management/csit/accounts/{subject}/km-access` | HTTPS；`csit-provisioning-dev` M2M `identity.accounts.manage`，有效 CSIT Admin actor；拒絕自我修改 | JSON `{enabled, role, actorIdentityUserId, correlationId}`；啟用時 role 僅 `User`／`Admin`，撤銷時為 null；200 回傳身分／KM 版本／correlation ID；錯誤 400／403／409，來源故障 5xx。所有變更稽核並增 KM 授權版本。 |
| `GET https://csit-dev-da40.duckdns.org:7444/api/integrations/km/v2/identities/{subject}/km-access-status` | 原 `km-csit-integration-dev` M2M bearer、audience `csit.integration.dev`、scope `csit.document.read` | CSIT 代理上列權威狀態；未知 ID 404、權威不可用或時間戳超過 60 秒 503、M2M 無效 401／403；`no-store`。 |
| `GET .../api/integrations/km/v2/identities/{subject}/access-status` | 同上 | 原 CSIT 來源授權查詢；新增 KM 欄位 `kmAccessStatus`, `kmRole`, `kmAuthorizationVersion`, `csitAccessActive`。顯式 KM-only 可回傳有效 KM 身分類別與部門；撤權後 `isActive=false`。舊 OIDC 相容路徑不構成中央 KM 授權。 |

KM 須將 subject 與自己已驗證的真實 Session 綁定，逐次核對 `isActive`、`securityVersion`、`kmAuthorizationVersion`、分類及部門。中央資格不取代文件來源政策。KM Admin 也不能跨部門讀取 TestReport 或驗證附件。若權威狀態不可用，維持拒絕。

## 文件來源政策

`GET .../api/integrations/km/v2/documents/{documentId}/access-policy?version={n}&sourceType={type}` 保持 `csit.document.read` M2M 與 `no-store`；回傳穩定 `documentId`, `version`, `sourceType`, `sourceEntityId`, `owningDepartment`, `accessScope`, `permissionVersion`, `effectiveStatus`, `isRevoked`, `isCurrentVersion`, `currentVersion`, `publicationStatus`, `policyHash` 與固定的部門隔離規則。既有五種 source type 為 `TestReport`、`VerificationApplicationAttachment`、`DocumentLibraryFile`、`EquipmentAttachment`、`VendorFile`。未知／未分類／未發布／已撤銷／非當前版本不得讀取；TestReport 與驗證附件的外部讀取必須與來源案件的權威部門一致，Grant、Admin、Team Leader 不得越權。

CSIT 目前無獨立認證案件／認證報告來源模型及穩定 ID、版本、部門、發布與撤銷生命週期，故無法提供認證來源政策。KM 認證資料功能維持不可用，不得以驗證附件或檔名冒充認證案件。合法歷史版本尚無核准的版本級可讀政策，現行 `isCurrentVersion=false` 一律拒絕。非 CSIT 匯入技術套件由 KM 負責共享核准、來源紀錄、政策版本與撤銷；外部標籤本身不授權 RD 讀取。

## 設備即時狀態

`GET https://csit-dev-da40.duckdns.org:7444/api/integrations/km/v2/equipment/{equipmentId}/live-status?subject={identityGuid}` 使用原 KM M2M bearer、audience `csit.integration.dev`、scope `csit.document.read`。CSIT 再向 Shared Identity 驗證該 subject 有顯式啟用的 KM 資格、有效分類與部門、60 秒內權威查詢時間；沒有中央資格者不得使用此 API。KM 必須以自己當前已驗證的 Session subject 呼叫，不得代用其他使用者。

200 的共同六欄為 `equipmentId`, `equipmentName`, `model`, `isInUse`, `custodian`, `checkedAtUtc`。Shared Identity 權威 `identityCategory=CsitStaff` 的內部人員另取得 `borrowedUntilUtc`，值為目前 `Borrowed` 紀錄既有 `EndTime` 的 ISO 8601 UTC 時間，例如 `2026-12-10T04:00:00+00:00`（台灣時間 2026-12-10 12:00）。沒有借出紀錄、借出紀錄互相矛盾或結束時間無法確認時，此欄為 `null`。`identityCategory=RdApplicant` 的外部 RD 回應維持共同六欄，完全不含 `borrowedUntilUtc`；不依帳號名稱、Email 或 KM 角色推定內部身分。

`isInUse` 只由權威 `Borrowed` 預約狀態判定；未來或已核准但未借出的預約不算使用中，已歸還不算使用中，逾期未歸還仍算使用中。結束時間不從其他未來預約推定。保管人取現行設備保管人資料。查無設備 404，無 KM 資格 403，身分／預約／保管人權威不可確認 503 `unable_to_confirm`，M2M 無效 401／403。回應不含目前使用者、預約人、預約詳情、歷史、維修、校正或其他完整設備 DTO 欄位。

### 設備名稱／型號搜尋

`GET https://csit-dev-da40.duckdns.org:7444/api/integrations/km/v2/equipment/search?subject={identityGuid}&q={term}&page=1&pageSize=20` 沿用同一 KM M2M bearer、audience `csit.integration.dev`、scope `csit.document.read`、中央 KM Access 及身分類別檢查。`subject` 必須由 KM 後端目前有效 Session 的已驗證 subject 取得，前端不能指定或覆寫。查詢字串去除前後空白後長度 2–100，名稱與型號皆做不分大小寫的文字包含搜尋；`page` 為 1–100，`pageSize` 為 1–50，省略時為 1／20。結果按名稱、設備 ID 排序。回應 `no-store`。

200 回應 `{ "items": [{ "equipmentId": "...", "equipmentName": "...", "model": "...", "checkedAtUtc": "..." }], "page": 1, "pageSize": 20, "hasMore": false }`；每筆只有指定四欄，`items=[]` 表示已確認沒有符合設備。`hasMore` 供分頁，單次最多 50 筆；不回傳完整內部設備 DTO。參數無效 400 `invalid_request`，M2M 無效 401／403，KM 資格不符 403 `km_access_denied`，身分或設備資料權威不可確認 503 `authority_unavailable`／`unable_to_confirm`。選定設備後呼叫既有 `GET /api/integrations/km/v2/equipment/{equipmentId}/live-status?subject={identityGuid}`，保留其原有授權要求。

## 上線檢查

KM DEV 已轉向中央 KM Access 與環境政策；正式驗收仍須以真實內部、RD-A／RD-B 身分完成登入、撤權、部門隔離與權威故障測試。正式上線前須逐筆確認合法中央 KM 資格；不可批量授予所有 CSIT 帳號。認證來源與歷史版本政策另需真實業務模型及核准規則；在此之前持續拒絕。
