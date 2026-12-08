# KM 中央使用資格與來源授權介接契約（DEV）

依據 [KM 使用資格與專區隔離契約](https://github.com/pattymou/KM-System/blob/54e19ea5ac38969e11aaaa8f772863c265616130/docs/KM_ACCESS_CAPABILITIES.md) 與本版 CSIT／Shared Identity 實作。本文件描述 DEV 介接，不代表 KM 3030 已更新或完成真實登入驗收。

## 系統資格與角色

Shared Identity 使用原有 `SystemAccess`、`SystemRole`、`UserSystemRole`，以 `SystemCode=CSIT` 與 `SystemCode=KM` 分別管理。停用共用帳號會拒絕兩系統登入；單獨撤銷 KM 不會授予或撤銷 CSIT 資格。KM role 僅使用目前 KM Control 實作接受的 `User`、`Admin`。目前 KM Control **沒有 Editor role**，不得自行寫入該角色。CSIT Admin 不會自動成為 KM Admin；RD 取得 KM 資格也不會啟用 CSIT。

共用帳號管理頁可分別設定 CSIT 使用資格與 KM User／Admin／撤銷。KM 管理寫入需 CSIT 帳號管理 M2M token、具現行 CSIT Admin 的 actor、不同於 actor 的目標帳號及 correlation ID。CSIT Team Leader 不可管理 KM。CSIT 資格關閉時保留已核實的 `CsitStaff`／`RdApplicant` 身分類別，供 KM 分類；CSIT OIDC policy 仍要求啟用的 CSIT 資格。

為避免現有 KM Control Grant 被無條件清除，尚無 KM 中央紀錄的既有 CSIT 帳號仍可通過原 `km-dev` OIDC 入口，但 KM Control 綁定與 instance Grant 仍是必要的最後授權。**這是遷移相容期，不代表取得中央 KM 使用資格。**一旦建立 KM 紀錄，`Disabled` 會優先拒絕原路徑。要完全移除相容期，KM 管理者須依原 Control 綁定逐筆核對並授予中央資格；不得批量授予全部 CSIT 帳號。

## OIDC

原 `km-dev` confidential client、secret、audience、`(iss,sub)`、Authorization Code + PKCE S256、scope `openid profile email`、登入回呼 `https://km-dev-da40.duckdns.org:3030/oidc/callback` 及登出回呼 `https://km-dev-da40.duckdns.org:3030/oidc/logout/callback` 維持。原有六個權威身分 claim：`account`、`department`、`csit_roles`、`security_version`、`authorization_version`、`data_access_level` 維持在 ID Token；顯式 KM 資格另有 `km_role` 與 `km_authorization_version`。KM-only 帳號的 `authorization_version` 是 KM 版本，雙資格帳號的舊欄位仍是 CSIT 版本；KM 應同時驗證 `km_authorization_version`。`csit_roles` 是身分類別，不代表 CSIT Access 啟用。不得依帳號名稱、Email 或部門文字推導分類。

共用帳號停用／恢復、部門變更會更新 `security_version`；CSIT 或 KM 資格與角色變更會更新各自 `authorization_version`。Shared Identity 原始登入 Cookie 保存兩套版本並逐次與權威來源比對；不符、帳號停用或來源不可用時拒絕 Cookie，不替舊 Cookie 換發新權限。更新後既有 Cookie 缺少 KM 版本欄位會要求重新登入。

## 身分狀態與中央管理 API

| 介接 | 授權 | 回應／錯誤 |
|---|---|---|
| `GET https://csit-identity-dev.duckdns.org:7443/internal/km/access-status/{subject}` | HTTPS Basic，僅原 `km-dev` 或 CSIT OIDC confidential client；`Cache-Control: no-store` | `subject`, `account`, `department`, `identityCategory`, `csitAccessActive`, `csitRoles`, `kmAccessStatus`, `kmRole`, `isActive`, `securityVersion`, `kmAuthorizationVersion`, `csitAuthorizationVersion`, `checkedAtUtc`；未知 ID 404、憑證不符 401、非 HTTPS 400。`NotConfigured` 並非 KM 授權。 |
| `PUT /internal/management/csit/accounts/{subject}/km-access` | HTTPS；`csit-provisioning-dev` M2M `identity.accounts.manage`，有效 CSIT Admin actor；拒絕自我修改 | JSON `{enabled, role, actorIdentityUserId, correlationId}`；啟用時 role 僅 `User`／`Admin`，撤銷時為 null；200 回傳身分／KM 版本／correlation ID；錯誤 400／403／409，來源故障 5xx。所有變更稽核並增 KM 授權版本。 |
| `GET https://csit-dev-da40.duckdns.org:7444/api/integrations/km/v2/identities/{subject}/km-access-status` | 原 `km-csit-integration-dev` M2M bearer、audience `csit.integration.dev`、scope `csit.document.read` | CSIT 代理上列權威狀態；未知 ID 404、權威不可用或時間戳超過 60 秒 503、M2M 無效 401／403；`no-store`。 |
| `GET .../api/integrations/km/v2/identities/{subject}/access-status` | 同上 | 原 CSIT 來源授權查詢；新增 KM 欄位 `kmAccessStatus`, `kmRole`, `kmAuthorizationVersion`, `csitAccessActive`。顯式 KM-only 可回傳有效 KM 身分類別與部門；撤權後 `isActive=false`。舊相容帳號仍須原 KM Control Grant。 |

KM 須將 subject 與自己已驗證的真實 Session 綁定，逐次核對 `isActive`、`securityVersion`、`kmAuthorizationVersion`、分類及部門。中央資格不取代 KM Control 帳號綁定、instance Grant 或文件來源政策。KM Admin 也不能跨部門讀取 TestReport 或驗證附件。若權威狀態不可用，維持拒絕。

## 文件來源政策

`GET .../api/integrations/km/v2/documents/{documentId}/access-policy?version={n}&sourceType={type}` 保持 `csit.document.read` M2M 與 `no-store`；回傳穩定 `documentId`, `version`, `sourceType`, `sourceEntityId`, `owningDepartment`, `accessScope`, `permissionVersion`, `effectiveStatus`, `isRevoked`, `isCurrentVersion`, `currentVersion`, `publicationStatus`, `policyHash` 與固定的部門隔離規則。既有五種 source type 為 `TestReport`、`VerificationApplicationAttachment`、`DocumentLibraryFile`、`EquipmentAttachment`、`VendorFile`。未知／未分類／未發布／已撤銷／非當前版本不得讀取；TestReport 與驗證附件的外部讀取必須與來源案件的權威部門一致，Grant、Admin、Team Leader 不得越權。

CSIT 目前無獨立認證案件／認證報告來源模型及穩定 ID、版本、部門、發布與撤銷生命週期，故無法提供認證來源政策。KM 認證資料功能維持不可用，不得以驗證附件或檔名冒充認證案件。合法歷史版本尚無核准的版本級可讀政策，現行 `isCurrentVersion=false` 一律拒絕。非 CSIT 匯入技術套件由 KM 負責共享核准、來源紀錄、政策版本與撤銷；外部標籤本身不授權 RD 讀取。

## 設備即時狀態

`GET https://csit-dev-da40.duckdns.org:7444/api/integrations/km/v2/equipment/{equipmentId}/live-status?subject={identityGuid}` 使用原 KM M2M bearer、audience `csit.integration.dev`、scope `csit.document.read`。CSIT 再向 Shared Identity 驗證該 subject 有顯式啟用的 KM 資格、有效分類與部門、60 秒內權威查詢時間；沒有中央資格者不得使用此 API。KM 必須以自己當前已驗證的 Session subject 呼叫，不得代用其他使用者。

200 僅回 `equipmentId`, `equipmentName`, `model`, `isInUse`, `custodian`, `checkedAtUtc`。`isInUse` 只由權威 `Borrowed` 預約狀態判定；未來或已核准但未借出的預約不算使用中，逾期未歸還仍算使用中。保管人取現行設備保管人資料。查無設備 404，無 KM 資格 403，身分／預約／保管人權威不可確認 503 `unable_to_confirm`，M2M 無效 401／403。回應不含目前使用者、預約人、預約詳情、歷史、維修、校正或其他完整設備 DTO 欄位。

## 上線檢查

KM 3030 需更新為同時核對中央 KM 版本及原 Control Grant，並以原本的五個合成帳號與真實內部、RD-A／RD-B 身分完成登入、撤權、部門隔離與權威故障驗收。正式上線前須取得既有 Control 綁定／Grant 的核對清單，逐筆賦予中央 KM 資格，之後才可移除相容期的 CSIT eligibility fallback。認證來源與歷史版本政策另需真實業務模型及核准規則；在此之前持續拒絕。
