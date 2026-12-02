[CmdletBinding()]
param(
    [ValidateSet(
        'Provision',
        'Status',
        'RetryTestReports',
        'MutateVersionV2',
        'MutateRevokeGrant',
        'MutatePolicyChange',
        'MutateDisableIdentity',
        'MutateDeleteDocument',
        'MutateDuplicateOutOfOrder',
        'Cleanup'
    )]
    [string]$Action = 'Provision',

    [string]$TargetAccount = 'synth_user_rdb_eng',
    [switch]$Reenable,
    [switch]$RevokePolicy,
    [switch]$SkipRuntimeReload
)

$ErrorActionPreference = 'Stop'

# ==============================================================================
# Strict DEV-only Safety Guard (ATP-CSITP01 / sit_department_system_dev only)
# ==============================================================================
if ($env:COMPUTERNAME -ne 'ATP-CSITP01') {
    throw "DEV_GUARD_FAILED: Refusing to run on host '$env:COMPUTERNAME'. Expected 'ATP-CSITP01'."
}
$runtimeJsonPath = 'C:\ProgramData\CSIT-DEV\secrets\runtime.json'
if (-not (Test-Path -LiteralPath $runtimeJsonPath)) {
    throw "DEV_GUARD_FAILED: '$runtimeJsonPath' not found."
}
$rt = Get-Content -LiteralPath $runtimeJsonPath -Raw | ConvertFrom-Json
$pgConn = [string]$rt.'ConnectionStrings:Postgres'
$pgParts = @{}
foreach ($kv in ($pgConn -split ';')) {
    if ($kv -match '^([^=]+)=(.*)$') {
        $pgParts[$matches[1].Trim().ToLower()] = $matches[2].Trim()
    }
}
$dbHost = if ($pgParts['host']) { $pgParts['host'] } elseif ($pgParts['server']) { $pgParts['server'] } else { '127.0.0.1' }
$dbPort = if ($pgParts['port']) { $pgParts['port'] } else { '5432' }
$dbName = [string]$pgParts['database']
$dbUser = if ($pgParts['username']) { $pgParts['username'] } elseif ($pgParts['user id']) { $pgParts['user id'] } else { $pgParts['uid'] }
$dbPass = if ($pgParts['password']) { $pgParts['password'] } else { $pgParts['pwd'] }
if ($dbName -ne 'sit_department_system_dev') {
    throw "DEV_GUARD_FAILED: Refusing to touch database '$dbName'. Only 'sit_department_system_dev' is permitted."
}

$psql = 'C:\Program Files\PostgreSQL\16\bin\psql.exe'
if (-not (Test-Path -LiteralPath $psql)) {
    $psql = (Get-ChildItem 'C:\Program Files\PostgreSQL' -Recurse -Filter psql.exe -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
}
if (-not $psql) { throw 'psql.exe not found.' }

$nasRoot = ([string]$rt.'DocumentStorage:RootPath').TrimEnd('\')
if ($nasRoot -ne '\\AI-NAS\Workspace_B\CSIT_RAW_DATA_DEV') {
    throw "DEV_GUARD_FAILED: Unexpected DEV DocumentStorage:RootPath '$nasRoot'."
}
$authority = ([string]$rt.'SharedIdentity:Authority').TrimEnd('/')
$provClientId = [string]$rt.'SharedIdentity:ProvisioningClientId'
$provClientSecret = [string]$rt.'SharedIdentity:ProvisioningClientSecret'
$adminActorSubject = 'c0005447-393e-4353-b15c-347e38e1c997' # DEV Shared Identity admin actor

# Deterministic Phase 1 Synthetic Identifiers (strictly isolated & self-cleaning)
$L3FolderId = '6ebbece1-ce6d-4599-a628-1e9d8ff05383' # 技術文件 / Wi-Fi / Wi-Fi7
$VerificationModuleId = '6c8f00c2-a4b2-4474-96d7-446adf4b584f'
$EquipmentId = 'SYNTH-EQ-DEV-ISO-001'
$SynthRdbTeamOptionId = '11000099-0001-4000-8000-000000000099'
$SynthRdbTeamRoutingId = '11000099-0002-4000-8000-000000000099'

$SyntheticUsers = @(
    @{ Code = 'SYNTH-USER-CSIT-STAFF';   Account = 'synth_user_csit_staff';   EmpNo = 'SYNTHP101'; Dept = 'CSIT'; Team = 'DEV-TEST-TEAM';         Role = 'CsitStaff';   Access = 'Editor';   Active = $true;  Leader = $false; Email = 'synth_user_csit_staff@askey.com';   Pos = 'Test Engineer' },
    @{ Code = 'SYNTH-USER-CSIT-ADMIN';   Account = 'synth_user_csit_admin';   EmpNo = 'SYNTHP102'; Dept = 'CSIT'; Team = 'DEV-TEST-TEAM';         Role = 'Admin';       Access = 'Editor';   Active = $true;  Leader = $false; Email = 'synth_user_csit_admin@askey.com';   Pos = 'System Admin' },
    @{ Code = 'SYNTH-USER-RDA-ENG';      Account = 'synth_user_rda_eng';      EmpNo = 'SYNTHP103'; Dept = 'RD-A'; Team = 'DEV-TEST-TEAM';         Role = 'RdApplicant'; Access = 'Editor';   Active = $true;  Leader = $false; Email = 'synth_user_rda_eng@askey.com';      Pos = 'RD Engineer' },
    @{ Code = 'SYNTH-USER-RDB-ENG';      Account = 'synth_user_rdb_eng';      EmpNo = 'SYNTHP104'; Dept = 'RD-B'; Team = 'DEV-TEST-TEAM';         Role = 'RdApplicant'; Access = 'Editor';   Active = $true;  Leader = $false; Email = 'synth_user_rdb_eng@askey.com';      Pos = 'RD Engineer' },
    @{ Code = 'SYNTH-USER-RDB-LEAD';     Account = 'synth_user_rdb_lead';     EmpNo = 'SYNTHP105'; Dept = 'RD-B'; Team = 'SYNTH-KM-P1-RDB-TEAM';  Role = 'RdApplicant'; Access = 'Editor';   Active = $true;  Leader = $true;  Email = 'synth_user_rdb_lead@askey.com';     Pos = 'RD Team Leader' },
    @{ Code = 'SYNTH-USER-RDA-INACTIVE'; Account = 'synth_user_rda_inactive'; EmpNo = 'SYNTHP106'; Dept = 'RD-A'; Team = 'DEV-TEST-TEAM';         Role = 'RdApplicant'; Access = 'ReadOnly'; Active = $false; Leader = $false; Email = 'synth_user_rda_inactive@askey.com'; Pos = 'Former RD Engineer' }
)

$DocSharedId       = '11000001-0001-4000-8000-000000000001'
$DocSharedV2Id     = '11000001-0002-4000-8000-000000000001'
$DocInternalId     = '11000002-0001-4000-8000-000000000002'
$DocDeptGrantId    = '11000003-0001-4000-8000-000000000003'
$TrCsitDocId       = '11000004-0001-4000-8000-000000000004'
$TrCsitEntityId    = '11000004-0002-4000-8000-000000000004'
$TrRdaDocId        = '11000005-0001-4000-8000-000000000005'
$TrRdaEntityId     = '11000005-0002-4000-8000-000000000005'
$TrRdbDocId        = '11000006-0001-4000-8000-000000000006'
$TrRdbEntityId     = '11000006-0002-4000-8000-000000000006'

$Phase1AllowedDocIds = @(
    $DocSharedId, $DocInternalId, $DocDeptGrantId,
    $TrCsitDocId, $TrRdaDocId, $TrRdbDocId
)

function Invoke-Psql([string]$Sql) {
    $env:PGPASSWORD = $dbPass
    try {
        $out = $Sql | & $psql -h $dbHost -p $dbPort -U $dbUser -d $dbName -v ON_ERROR_STOP=1 -P pager=off -w 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw "psql failed (exit $LASTEXITCODE): $($out -join "`n")"
        }
        return $out
    } finally {
        Remove-Item Env:PGPASSWORD -ErrorAction SilentlyContinue
    }
}

function Get-ProvisioningToken([string]$Scope) {
    $resp = Invoke-RestMethod -Method Post -Uri "$authority/connect/token" `
        -ContentType 'application/x-www-form-urlencoded' -Body @{
            grant_type    = 'client_credentials'
            client_id     = $provClientId
            client_secret = $provClientSecret
            scope         = $Scope
        }
    return [string]$resp.access_token
}

function Get-AllSharedIdentityAccounts {
    $tok = Get-ProvisioningToken 'identity.accounts.read'
    return @(Invoke-RestMethod -Method Get -Uri "$authority/internal/management/csit/accounts" `
        -Headers @{ Authorization = "Bearer $tok" })
}

function Test-SessionStatusActive([string]$SubjectId) {
    $cid = [string]$rt.'SharedIdentity:ClientId'
    $csec = [string]$rt.'SharedIdentity:ClientSecret'
    $basic = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes("${cid}:${csec}"))
    try {
        $resp = Invoke-RestMethod -Method Get -Uri "$authority/internal/csit/session-status/$SubjectId" `
            -Headers @{ Authorization = "Basic $basic" } -ErrorAction Stop
        return $resp
    } catch {
        return $null
    } finally {
        Remove-Variable csec, basic -ErrorAction SilentlyContinue
    }
}

function Complete-SyntheticFirstPasswordOnboarding([string]$SubjectId, [string]$Account, [string]$TempPassword) {
    # Ephemeral high-entropy password (held only in memory, never logged or persisted)
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $bytes = New-Object byte[] 24
    $rng.GetBytes($bytes)
    $rng.Dispose()
    $ephemeralChars = [System.Collections.Generic.List[char]]::new()
    $sets = @('ABCDEFGHJKLMNPQRSTUVWXYZ', 'abcdefghijkmnopqrstuvwxyz', '23456789', '!@#$%^&*')
    for ($i = 0; $i -lt $bytes.Length; $i++) {
        $pool = $sets[$i % $sets.Count]
        $ephemeralChars.Add($pool[$bytes[$i] % $pool.Length])
    }
    $ephemeralSecret = -join $ephemeralChars
    try {
        $session = New-Object Microsoft.PowerShell.Commands.WebRequestSession
        $loginPage = Invoke-WebRequest -Uri "$authority/account/login" -WebSession $session -UseBasicParsing
        if ($loginPage.Content -notmatch 'name="__RequestVerificationToken"[^>]*value="([^"]+)"') {
            throw "Failed to extract antiforgery token from /account/login for $Account"
        }
        $loginToken = [System.Net.WebUtility]::HtmlDecode($matches[1])
        $null = Invoke-WebRequest -Method Post -Uri "$authority/account/login" -WebSession $session -UseBasicParsing `
            -ContentType 'application/x-www-form-urlencoded' -Body @{
                '__RequestVerificationToken' = $loginToken
                'account'                    = $Account
                'password'                   = $TempPassword
                'returnUrl'                  = '/'
            }

        $changePage = Invoke-WebRequest -Uri "$authority/account/change-password" -WebSession $session -UseBasicParsing
        if ($changePage.Content -notmatch 'name="__RequestVerificationToken"[^>]*value="([^"]+)"') {
            throw "Failed to extract antiforgery token from /account/change-password for $Account"
        }
        $changeToken = [System.Net.WebUtility]::HtmlDecode($matches[1])
        $null = Invoke-WebRequest -Method Post -Uri "$authority/account/change-password" -WebSession $session -UseBasicParsing `
            -ContentType 'application/x-www-form-urlencoded' -Body @{
                '__RequestVerificationToken' = $changeToken
                'currentPassword'            = $TempPassword
                'newPassword'                = $ephemeralSecret
                'confirmPassword'            = $ephemeralSecret
                'returnUrl'                  = '/'
            }
    } finally {
        Remove-Variable ephemeralSecret, ephemeralChars, TempPassword, bytes -ErrorAction SilentlyContinue
    }
}

function New-SyntheticPdf([string]$Path, [string[]]$Lines) {
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }

    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine('BT')
    [void]$sb.AppendLine('/F1 11 Tf')
    [void]$sb.AppendLine('40 760 Td')
    [void]$sb.AppendLine('15 TL')
    foreach ($line in $Lines) {
        $escaped = $line.Replace('\', '\\').Replace('(', '\(').Replace(')', '\)')
        [void]$sb.AppendLine("($escaped) Tj T*")
    }
    [void]$sb.AppendLine('ET')
    $streamContent = $sb.ToString()
    $streamBytes = [System.Text.Encoding]::ASCII.GetBytes($streamContent)

    $objects = @(
        "1 0 obj`n<< /Type /Catalog /Pages 2 0 R >>`nendobj`n",
        "2 0 obj`n<< /Type /Pages /Kids [3 0 R] /Count 1 >>`nendobj`n",
        "3 0 obj`n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>`nendobj`n",
        "4 0 obj`n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>`nendobj`n",
        "5 0 obj`n<< /Length $($streamBytes.Length) >>`nstream`n$streamContent`nendstream`nendobj`n"
    )

    $ms = New-Object System.IO.MemoryStream
    $header = [System.Text.Encoding]::ASCII.GetBytes("%PDF-1.4`n")
    $ms.Write($header, 0, $header.Length)
    $offsets = New-Object System.Collections.Generic.List[int]
    foreach ($obj in $objects) {
        $offsets.Add([int]$ms.Position)
        $b = [System.Text.Encoding]::ASCII.GetBytes($obj)
        $ms.Write($b, 0, $b.Length)
    }
    $xrefPos = [int]$ms.Position
    $xrefSb = New-Object System.Text.StringBuilder
    [void]$xrefSb.AppendLine('xref')
    [void]$xrefSb.AppendLine("0 $($objects.Count + 1)")
    [void]$xrefSb.AppendLine('0000000000 65535 f ')
    foreach ($off in $offsets) {
        [void]$xrefSb.AppendLine(('{0:D10} 00000 n ' -f $off))
    }
    [void]$xrefSb.AppendLine('trailer')
    [void]$xrefSb.AppendLine("<< /Size $($objects.Count + 1) /Root 1 0 R >>")
    [void]$xrefSb.AppendLine('startxref')
    [void]$xrefSb.AppendLine("$xrefPos")
    [void]$xrefSb.AppendLine('%%EOF')
    $tail = [System.Text.Encoding]::ASCII.GetBytes($xrefSb.ToString())
    $ms.Write($tail, 0, $tail.Length)

    $pdfBytes = $ms.ToArray()
    [System.IO.File]::WriteAllBytes($Path, $pdfBytes)
    $sha = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    return @{ Path = $Path; Size = $pdfBytes.Length; Sha256 = $sha }
}

function Update-DevWhitelist([string[]]$AddIds, [string[]]$RemoveIds = @()) {
    $raw = Get-Content -LiteralPath $runtimeJsonPath -Raw | ConvertFrom-Json
    $current = @($raw.KmIsolatedDev.SyntheticFilter.AllowedDocumentIds | ForEach-Object { [string]$_ })
    $set = New-Object System.Collections.Generic.List[string]
    foreach ($id in $current) {
        if (-not [string]::IsNullOrWhiteSpace($id) -and ($RemoveIds -notcontains $id) -and ($set -notcontains $id)) {
            $set.Add($id)
        }
    }
    foreach ($id in $AddIds) {
        if (-not [string]::IsNullOrWhiteSpace($id) -and ($set -notcontains $id)) {
            $set.Add($id)
        }
    }
    $changed = ($set.Count -ne $current.Count) -or (@(Compare-Object $current $set).Count -gt 0)
    if ($changed) {
        $raw.KmIsolatedDev.SyntheticFilter.AllowedDocumentIds = @($set)
        $json = $raw | ConvertTo-Json -Depth 12
        [System.IO.File]::WriteAllText($runtimeJsonPath, $json, [System.Text.UTF8Encoding]::new($false))
        Write-Host "WHITELIST_UPDATED count=$($set.Count)"
        if (-not $SkipRuntimeReload) {
            $maint = Join-Path $PSScriptRoot 'Request-DevRuntimeMaintenance.ps1'
            $currentFile = 'C:\ProgramData\CSIT-DEV\state\current.json'
            if ((Test-Path -LiteralPath $maint) -and (Test-Path -LiteralPath $currentFile)) {
                $cur = Get-Content -LiteralPath $currentFile -Raw | ConvertFrom-Json
                $oldPid = [int]$cur.Pid
                & $maint -Sha ([string]$cur.Sha) -RuntimePid $oldPid -Reason 'Update KmIsolatedDev synthetic whitelist for KM Phase 1 E2E' | Out-Host
                Start-ScheduledTask -TaskName 'CSIT DEV Ready Watcher' -ErrorAction SilentlyContinue
                $deadline = (Get-Date).AddSeconds(60)
                $reloaded = $false
                while ((Get-Date) -lt $deadline) {
                    Start-Sleep -Seconds 2
                    $nowCur = Get-Content -LiteralPath $currentFile -Raw | ConvertFrom-Json
                    if ([int]$nowCur.Pid -ne $oldPid -and [int]$nowCur.Pid -gt 0) {
                        Write-Host "RUNTIME_RELOADED oldPid=$oldPid newPid=$($nowCur.Pid) reloadedAt=$($nowCur.ConfigReloadedAtUtc)"
                        $reloaded = $true
                        break
                    }
                }
                if (-not $reloaded) {
                    throw "RUNTIME_RELOAD_TIMEOUT: CSIT DEV PID remained $oldPid after 60s; aborting outbox insertion to prevent misrouting."
                }
            }
        }
    } else {
        Write-Host "WHITELIST_UNCHANGED count=$($set.Count)"
    }
}

function Ensure-SyntheticIdentities {
    Write-Host '=== 1. PROVISIONING 6 SYNTHETIC IDENTITIES (Shared Identity DEV + CSIT users/team_routings) ==='
    $existing = Get-AllSharedIdentityAccounts
    $byAccount = @{}
    foreach ($a in $existing) { $byAccount[$a.account.ToLowerInvariant()] = $a }

    $provToken = $null
    $manageToken = $null

    foreach ($u in $SyntheticUsers) {
        $accKey = $u.Account.ToLowerInvariant()
        if (-not $byAccount.ContainsKey($accKey)) {
            if (-not $provToken) { $provToken = Get-ProvisioningToken 'identity.provision' }
            $payload = @{
                employeeNo              = $u.EmpNo
                account                 = $u.Account
                displayName             = $u.Code
                department              = $u.Dept
                teamCode                = $u.Team
                position                = $u.Pos
                email                   = $u.Email
                extension               = '9001'
                csitRole                = $u.Role
                dataAccessLevel         = $u.Access
                createdByIdentityUserId = $adminActorSubject
                correlationId           = [guid]::NewGuid().ToString('D')
                idempotencyKey          = "synth-km-p1-$accKey-v1"
            } | ConvertTo-Json -Depth 4
            $created = Invoke-RestMethod -Method Post -Uri "$authority/internal/management/csit/accounts" `
                -Headers @{ Authorization = "Bearer $provToken" } -ContentType 'application/json' -Body $payload
            Write-Host "CREATED_IDENTITY code=$($u.Code) account=$($u.Account) sub=$($created.identityUserId)"
        } else {
            Write-Host "REUSED_IDENTITY code=$($u.Code) account=$($u.Account) sub=$($byAccount[$accKey].identityUserId) status=$($byAccount[$accKey].accountStatus)"
        }
    }

    # Re-fetch to inspect exact subject IDs & enforce Disabled on SYNTH-USER-RDA-INACTIVE
    $refreshed = Get-AllSharedIdentityAccounts
    $byAccount = @{}
    foreach ($a in $refreshed) { $byAccount[$a.account.ToLowerInvariant()] = $a }

    foreach ($u in $SyntheticUsers) {
        $acc = $byAccount[$u.Account.ToLowerInvariant()]
        $desiredStatus = if ($u.Active) { 'Active' } else { 'Disabled' }
        if ($acc.accountStatus -ne $desiredStatus -or $acc.department -ne $u.Dept -or $acc.csitRole -ne $u.Role) {
            if (-not $manageToken) { $manageToken = Get-ProvisioningToken 'identity.accounts.manage' }
            $upd = @{
                employeeNo          = $u.EmpNo
                displayName         = $u.Code
                department          = $u.Dept
                teamCode            = $u.Team
                position            = $u.Pos
                email               = $u.Email
                extension           = '9001'
                csitRole            = $u.Role
                dataAccessLevel     = $u.Access
                accountStatus       = $desiredStatus
                actorIdentityUserId = $adminActorSubject
                correlationId       = [guid]::NewGuid().ToString('D')
            } | ConvertTo-Json -Depth 4
            $res = Invoke-RestMethod -Method Put -Uri "$authority/internal/management/csit/accounts/$($acc.identityUserId)" `
                -Headers @{ Authorization = "Bearer $manageToken" } -ContentType 'application/json' -Body $upd
            Write-Host "UPDATED_IDENTITY code=$($u.Code) status=$desiredStatus secVer=$($res.securityVersion) authVer=$($res.authorizationVersion)"
        }

        # Complete first-time password onboarding via Shared Identity's real /account/change-password flow
        # so Active synthetic accounts pass Shared Identity's CanCreateNormalSession (session-status = 200).
        if ($u.Active) {
            $sess = Test-SessionStatusActive $acc.identityUserId
            if (-not $sess) {
                if (-not $provToken) { $provToken = Get-ProvisioningToken 'identity.provision' }
                $reissueBody = @{
                    createdByIdentityUserId = $adminActorSubject
                    correlationId           = [guid]::NewGuid().ToString('D')
                    idempotencyKey          = "synth-km-p1-onboard-$($u.Account)-$([guid]::NewGuid().ToString('N').Substring(0,8))"
                } | ConvertTo-Json -Depth 4
                $reissued = Invoke-RestMethod -Method Post -Uri "$authority/internal/management/csit/accounts/$($acc.identityUserId)/temporary-password" `
                    -Headers @{ Authorization = "Bearer $provToken" } -ContentType 'application/json' -Body $reissueBody
                Complete-SyntheticFirstPasswordOnboarding -SubjectId $acc.identityUserId -Account $u.Account -TempPassword ([string]$reissued.temporaryPassword)
                Remove-Variable reissued -ErrorAction SilentlyContinue
                $sess = Test-SessionStatusActive $acc.identityUserId
                if (-not $sess) {
                    throw "SESSION_ACTIVATION_FAILED: $($u.Account) ($($acc.identityUserId)) still not active on /internal/csit/session-status"
                }
                Write-Host "ONBOARDED_SESSION code=$($u.Code) sub=$($acc.identityUserId) secVer=$($sess.securityVersion) authVer=$($sess.authorizationVersion)"
            } else {
                Write-Host "SESSION_ALREADY_ACTIVE code=$($u.Code) sub=$($acc.identityUserId) secVer=$($sess.securityVersion) authVer=$($sess.authorizationVersion)"
            }
        }

        # Bind in CSIT DEV users table (same schema as SharedIdentityClaimsAdapter)
        $isAdminBool = if ($u.Role -eq 'Admin') { 'TRUE' } else { 'FALSE' }
        $sqlUser = @"
INSERT INTO users (id, identity_user_id, account, display_name, department, email, is_admin)
VALUES (gen_random_uuid(), '$($acc.identityUserId)', '$($u.Account)', '$($u.Code)', '$($u.Dept)', '$($u.Email)', $isAdminBool)
ON CONFLICT (identity_user_id) DO UPDATE
SET account = EXCLUDED.account,
    display_name = EXCLUDED.display_name,
    department = EXCLUDED.department,
    email = EXCLUDED.email,
    is_admin = EXCLUDED.is_admin;
"@
        Invoke-Psql $sqlUser | Out-Null
    }

    # Ensure synthetic Team option + TeamRouting for SYNTH-USER-RDB-LEAD
    $sqlTeam = @"
INSERT INTO system_options (id, category, name, value, sort, is_enabled, note, created_at, updated_at)
VALUES ('$SynthRdbTeamOptionId', 'Team', 'SYNTH-KM-P1-RDB-TEAM', 'SYNTH-KM-P1-RDB-TEAM', 990, TRUE,
        'Synthetic DEV Team for KM Phase 1 E2E', NOW(), NOW())
ON CONFLICT (id) DO UPDATE SET is_enabled = TRUE, updated_at = NOW();

INSERT INTO team_routings (id, team_option_id, leader_account, leader_display_name, is_enabled, created_at, updated_at)
VALUES ('$SynthRdbTeamRoutingId', '$SynthRdbTeamOptionId', 'synth_user_rdb_lead', 'SYNTH-USER-RDB-LEAD', TRUE, NOW(), NOW())
ON CONFLICT (id) DO UPDATE SET leader_account = 'synth_user_rdb_lead', is_enabled = TRUE, updated_at = NOW();
"@
    Invoke-Psql $sqlTeam | Out-Null
    Write-Host 'TEAM_ROUTING_ENSURED leader=synth_user_rdb_lead'
}

function Ensure-SyntheticDocuments {
    Write-Host '=== 2. PROVISIONING 6 SYNTHETIC DOCUMENTS & TEST REPORTS ==='
    $docRelDir = 'SYNTH_KM_P1\Documents'
    $trDir = Join-Path $nasRoot 'SYNTH_KM_P1\TestReports'
    $eqDir = Join-Path $nasRoot "設備儀器管理\設備資訊\$EquipmentId"

    # 1) SYNTH-DOC-SHARED-01 (DocumentLibraryFile, CSIT, SharedTechnical)
    $sharedFile = 'SYNTH-KM-ISO-DOC-SHARED-01.pdf'
    $sharedRel = "$docRelDir\$sharedFile"
    $sharedMeta = New-SyntheticPdf (Join-Path $nasRoot $sharedRel) @(
        'SYNTHETIC KM PHASE 1 SHARED TECHNICAL KNOWLEDGE DOCUMENT (NON-PRODUCTION)',
        'Document Code: SYNTH-DOC-SHARED-01',
        'Unique Search Keyword: KW_SYNTH_P1_SHARED_WIFI7_MLO_2026',
        'Owning Department: CSIT | Access Scope: SharedTechnical (Explicitly Approved)',
        'Topics: Wi-Fi 7 IEEE 802.11be MLO, LTE, 5G NR, Small Cell, CPE Reference Guide',
        '320 MHz MLO Target DL Throughput Baseline: 5800.0 Mbps',
        'Clear Channel Assessment (CCA) Threshold: -82.0 dBm',
        'CPE Thermal Design Envelope: 0 C to +55 C continuous operation',
        'Notice: Synthetic DEV test data only; safe for all authorized CSIT, RD-A, RD-B personnel.'
    )

    # 2) SYNTH-DOC-INTERNAL-01 (EquipmentAttachment on SYNTH-EQ-DEV-ISO-001, CSIT, CsitInternal)
    $internalFile = 'SYNTH-KM-ISO-DOC-INTERNAL-01.pdf'
    $internalMeta = New-SyntheticPdf (Join-Path $eqDir $internalFile) @(
        'SYNTHETIC KM PHASE 1 CSIT INTERNAL EQUIPMENT DOCUMENT (NON-PRODUCTION)',
        'Document Code: SYNTH-DOC-INTERNAL-01',
        'Unique Search Keyword: KW_SYNTH_P1_CSIT_INTERNAL_CHAMBER_CAL_2026',
        'Equipment ID: SYNTH-EQ-DEV-ISO-001 | Model: SYNTH-ISO-CHAMBER-M1',
        'Owning Department: CSIT | Access Scope: CsitInternal (External RD Strictly Forbidden)',
        'Internal Chamber Path-Loss Calibration Offset: 42.5 dB at 6.5 GHz',
        'Internal Chamber Noise Floor Baseline: -118.0 dBm/Hz',
        'Internal Maintenance Cycle: Quarterly CSIT Lab Staff Inspection Only',
        'Notice: Synthetic CSIT internal engineering data; must never leak to RD-A or RD-B.'
    )

    # 3) SYNTH-DOC-DEPT-GRANT-01 (DocumentLibraryFile, RD-A, DepartmentExclusive granted to RD-B)
    $grantFile = 'SYNTH-KM-ISO-DOC-DEPT-GRANT-01.pdf'
    $grantRel = "$docRelDir\$grantFile"
    $grantMeta = New-SyntheticPdf (Join-Path $nasRoot $grantRel) @(
        'SYNTHETIC KM PHASE 1 DEPARTMENT-EXCLUSIVE DOCUMENT WITH RD-B GRANT (NON-PRODUCTION)',
        'Document Code: SYNTH-DOC-DEPT-GRANT-01',
        'Unique Search Keyword: KW_SYNTH_P1_DEPT_GRANT_RDA_TO_RDB_2026',
        'Owning Department: RD-A | Approved Department Grant: RD-B',
        'Topic: Small Cell CPE Dual-Band Antenna Isolation Integration Note',
        'Target 5.5 GHz Antenna Port Isolation: >= 32.0 dB',
        'Board Bring-Up Power Rail Ripple Limit: <= 18.0 mVpp',
        'Notice: Synthetic DEV test data for DepartmentExclusive grant & revocation testing.'
    )

    # 4) SYNTH-TR-CSIT-01 (TestReport, CSIT, DepartmentExclusive)
    $trCsitFile = 'SYNTH-KM-ISO-TR-CSIT-01.pdf'
    $trCsitMeta = New-SyntheticPdf (Join-Path $trDir $trCsitFile) @(
        'SYNTHETIC KM PHASE 1 TEST REPORT - CSIT DEPARTMENT (NON-PRODUCTION)',
        'Report Code: SYNTH-TR-CSIT-01 | Owning Department: CSIT',
        'Unique Search Keyword: KW_SYNTH_P1_TR_CSIT_BASELINE_2026',
        'Equipment: SYNTH-EQ-DEV-ISO-001 (SYNTH-ISO-CHAMBER-M1) | DUT: SYNTH-CPE-CSIT-X1',
        'Test Item 1: Wi-Fi 7 6GHz 320MHz DL Throughput | Measured: 4820.5 Mbps | Limit: >= 4500.0 Mbps | Result: PASS',
        'Test Item 2: 6GHz TX EVM (MCS13) | Measured: -41.2 dB | Limit: <= -38.0 dB | Result: PASS',
        'Test Item 3: RX Sensitivity 6GHz MCS11 | Measured: -63.5 dBm | Limit: <= -60.0 dBm | Result: PASS',
        'Overall Verdict: PASS | Failure Count: 0 | Benchmark Tag: BM_SYNTH_CSIT_4820P5MBPS'
    )

    # 5) SYNTH-TR-RDA-01 (TestReport, RD-A, DepartmentExclusive)
    $trRdaFile = 'SYNTH-KM-ISO-TR-RDA-01.pdf'
    $trRdaMeta = New-SyntheticPdf (Join-Path $trDir $trRdaFile) @(
        'SYNTHETIC KM PHASE 1 TEST REPORT - RD-A DEPARTMENT (NON-PRODUCTION)',
        'Report Code: SYNTH-TR-RDA-01 | Owning Department: RD-A',
        'Unique Search Keyword: KW_SYNTH_P1_TR_RDA_ALPHA_SECRET_2026',
        'Equipment: SYNTH-EQ-DEV-ISO-001 (SYNTH-ISO-CHAMBER-M1) | DUT: SYNTH-RDA-ROUTER-A9',
        'Test Item 1: Wi-Fi 7 6GHz 320MHz DL Throughput | Measured: 3150.0 Mbps | Limit: >= 4500.0 Mbps | Result: FAIL',
        'Test Item 2: 6GHz TX EVM (MCS13) | Measured: -34.6 dB | Limit: <= -38.0 dB | Result: FAIL',
        'Test Item 3: 5GHz MIMO OTA Isolation | Measured: 28.4 dB | Limit: >= 25.0 dB | Result: PASS',
        'Root Cause Analysis: PA_THERMAL_THROTTLE_AT_78C and LO_PHASE_NOISE_DRIFT_RDA (Tag: RCA_SYNTH_RDA_PA_THROTTLE_78C)',
        'Overall Verdict: FAIL | Failure Count: 2 | Strictly RD-A Confidential (Admin & RD-B Forbidden)'
    )

    # 6) SYNTH-TR-RDB-01 (TestReport, RD-B, DepartmentExclusive)
    $trRdbFile = 'SYNTH-KM-ISO-TR-RDB-01.pdf'
    $trRdbMeta = New-SyntheticPdf (Join-Path $trDir $trRdbFile) @(
        'SYNTHETIC KM PHASE 1 TEST REPORT - RD-B DEPARTMENT (NON-PRODUCTION)',
        'Report Code: SYNTH-TR-RDB-01 | Owning Department: RD-B',
        'Unique Search Keyword: KW_SYNTH_P1_TR_RDB_BETA_SECRET_2026',
        'Equipment: SYNTH-EQ-DEV-ISO-001 (SYNTH-ISO-CHAMBER-M1) | DUT: SYNTH-RDB-SMALLCELL-B7',
        'Test Item 1: Wi-Fi 7 6GHz 320MHz DL Throughput | Measured: 5410.8 Mbps | Limit: >= 4500.0 Mbps | Result: PASS',
        'Test Item 2: 6GHz TX EVM (MCS13) | Measured: -43.9 dB | Limit: <= -38.0 dB | Result: PASS',
        'Test Item 3: 5G NR n78 ACLR | Measured: 49.7 dBc | Limit: >= 45.0 dBc | Result: PASS',
        'Overall Verdict: PASS | Failure Count: 0 | Benchmark Tag: BM_SYNTH_RDB_N78_49P7DBC',
        'Strictly RD-B Confidential (CSIT Admin & RD-A Forbidden)'
    )

    $sharedJobId = '11000001-0003-4000-8000-000000000001'
    $grantJobId  = '11000003-0003-4000-8000-000000000003'
    $trCsitRecId = '11000004-0003-4000-8000-000000000004'
    $trCsitCaseId = '11000004-0004-4000-8000-000000000004'
    $trCsitTaskId = '11000004-0005-4000-8000-000000000004'
    $trCsitAppId  = '11000004-0006-4000-8000-000000000004'
    $trRdaRecId  = '11000005-0003-4000-8000-000000000005'
    $trRdaCaseId = '11000005-0004-4000-8000-000000000005'
    $trRdaTaskId = '11000005-0005-4000-8000-000000000005'
    $trRdaAppId  = '11000005-0006-4000-8000-000000000005'
    $trRdbRecId  = '11000006-0003-4000-8000-000000000006'
    $trRdbCaseId = '11000006-0004-4000-8000-000000000006'
    $trRdbTaskId = '11000006-0005-4000-8000-000000000006'
    $trRdbAppId  = '11000006-0006-4000-8000-000000000006'

    $trDirEsc = $trDir.Replace("'", "''")
    $eqDirEsc = $eqDir.Replace("'", "''")
    $sharedRelEsc = $sharedRel.Replace("'", "''")
    $grantRelEsc = $grantRel.Replace("'", "''")

    $sqlDocs = @"
-- 1) SYNTH-DOC-SHARED-01 (DocumentLibraryFile, CSIT, SharedTechnical)
INSERT INTO document_files (id, document_id, version, folder_id, original_file_name, standard_file_name, content_type, uploaded_by, uploaded_at, file_size, sha256, relative_path, storage_area)
VALUES ('$DocSharedId', '$DocSharedId', 1, '$L3FolderId', '$sharedFile', 'DOC-$DocSharedId-$sharedFile', 'application/pdf', 'synth_user_csit_staff', NOW(), $($sharedMeta.Size), '$($sharedMeta.Sha256)', '$sharedRelEsc', 'Library')
ON CONFLICT (id) DO NOTHING;

INSERT INTO document_processing_jobs (id, document_file_id, status, attempt_count, created_at, updated_at, archive_status, archive_attempt_count, archive_sha256, archived_at)
VALUES ('$sharedJobId', '$DocSharedId', 'Pending', 0, NOW(), NOW(), 'Completed', 1, '$($sharedMeta.Sha256)', NOW())
ON CONFLICT (document_file_id) DO NOTHING;

INSERT INTO approval_audit_events (id, submission_id, source_menu_code, source_module_code, action, actor_account, occurred_at, reason)
SELECT '11000001-0007-4000-8000-000000000001', '$DocSharedId', 'document-library', 'document-library', 'ApprovalBypassed', 'synth_user_csit_admin', NOW(), 'Synthetic Phase 1 DEV fixture'
WHERE NOT EXISTS (SELECT 1 FROM approval_audit_events WHERE id = '11000001-0007-4000-8000-000000000001');

INSERT INTO approval_audit_events (id, submission_id, source_menu_code, source_module_code, action, actor_account, occurred_at, reason, attempt_number, details)
SELECT '11000001-0008-4000-8000-000000000001', '$DocSharedId', 'DocumentLibraryFile', 'km-document-access-policy', 'DocumentAccessPolicyUpdated', 'synth_user_csit_admin', NOW(),
       'Explicitly approved shared technical knowledge for Phase 1 E2E', 2,
       '{"accessScope":"SharedTechnical","owningDepartment":"CSIT","sharedTechnicalApproved":true,"allowedDepartments":[],"allowedAccounts":[],"isRevoked":false,"revokedAt":null}'
WHERE NOT EXISTS (SELECT 1 FROM approval_audit_events WHERE submission_id = '$DocSharedId' AND source_module_code = 'km-document-access-policy');

INSERT INTO km_integration_outbox (id, event_id, event_type, source_system, source_entity_type, source_entity_id, document_id, version, file_name, content_type, size_bytes, committed_at, status, retry_count, created_at, updated_at)
SELECT '11000001-0009-4000-8000-000000000001', '$sharedJobId', 'DocumentLibraryFileUploaded', 'CSIT', 'DocumentLibraryFile', '$DocSharedId', '$DocSharedId', 1, '$sharedFile', 'application/pdf', $($sharedMeta.Size), NOW(), 'Pending', 0, NOW(), NOW()
WHERE NOT EXISTS (SELECT 1 FROM km_integration_outbox WHERE document_id = '$DocSharedId' AND version = 1);

-- 2) SYNTH-DOC-INTERNAL-01 (EquipmentAttachment, CSIT, CsitInternal)
INSERT INTO apparatus_files ("Id", "ApparatusId", "FileName", original_file_name, "FilePath", "ContentType", "FileSize", "UploadEmp", "CreatedAt", sha256, archive_status, archive_attempt_count, archive_updated_at, is_raw_data_exported)
VALUES ('$DocInternalId', '$EquipmentId', '$internalFile', '$internalFile', '$eqDirEsc', 'application/pdf', $($internalMeta.Size), 'synth_user_csit_staff', NOW(), '$($internalMeta.Sha256)', 'Archived', 1, NOW(), FALSE)
ON CONFLICT ("Id") DO NOTHING;

INSERT INTO approval_audit_events (id, submission_id, source_menu_code, source_module_code, action, actor_account, occurred_at, reason)
SELECT '11000002-0007-4000-8000-000000000002', '$DocInternalId', 'equipment', 'equipment', 'ApprovalBypassed', 'synth_user_csit_admin', NOW(), 'Synthetic Phase 1 DEV fixture'
WHERE NOT EXISTS (SELECT 1 FROM approval_audit_events WHERE id = '11000002-0007-4000-8000-000000000002');

INSERT INTO km_integration_outbox (id, event_id, event_type, source_system, source_entity_type, source_entity_id, document_id, version, file_name, content_type, size_bytes, committed_at, status, retry_count, created_at, updated_at)
SELECT '11000002-0009-4000-8000-000000000002', '$DocInternalId', 'EquipmentDocumentArchived', 'CSIT', 'ApparatusFile', '$DocInternalId', '$DocInternalId', 1, '$internalFile', 'application/pdf', $($internalMeta.Size), NOW(), 'Pending', 0, NOW(), NOW()
WHERE NOT EXISTS (SELECT 1 FROM km_integration_outbox WHERE document_id = '$DocInternalId' AND version = 1);

-- 3) SYNTH-DOC-DEPT-GRANT-01 (DocumentLibraryFile, RD-A, DepartmentExclusive granted to RD-B)
INSERT INTO document_files (id, document_id, version, folder_id, original_file_name, standard_file_name, content_type, uploaded_by, uploaded_at, file_size, sha256, relative_path, storage_area)
VALUES ('$DocDeptGrantId', '$DocDeptGrantId', 1, '$L3FolderId', '$grantFile', 'DOC-$DocDeptGrantId-$grantFile', 'application/pdf', 'synth_user_rda_eng', NOW(), $($grantMeta.Size), '$($grantMeta.Sha256)', '$grantRelEsc', 'Library')
ON CONFLICT (id) DO NOTHING;

INSERT INTO document_processing_jobs (id, document_file_id, status, attempt_count, created_at, updated_at, archive_status, archive_attempt_count, archive_sha256, archived_at)
VALUES ('$grantJobId', '$DocDeptGrantId', 'Pending', 0, NOW(), NOW(), 'Completed', 1, '$($grantMeta.Sha256)', NOW())
ON CONFLICT (document_file_id) DO NOTHING;

INSERT INTO approval_audit_events (id, submission_id, source_menu_code, source_module_code, action, actor_account, occurred_at, reason)
SELECT '11000003-0007-4000-8000-000000000003', '$DocDeptGrantId', 'document-library', 'document-library', 'ApprovalBypassed', 'synth_user_csit_admin', NOW(), 'Synthetic Phase 1 DEV fixture'
WHERE NOT EXISTS (SELECT 1 FROM approval_audit_events WHERE id = '11000003-0007-4000-8000-000000000003');

INSERT INTO approval_audit_events (id, submission_id, source_menu_code, source_module_code, action, actor_account, occurred_at, reason, attempt_number, details)
SELECT '11000003-0008-4000-8000-000000000003', '$DocDeptGrantId', 'DocumentLibraryFile', 'km-document-access-policy', 'DocumentAccessPolicyUpdated', 'synth_user_csit_admin', NOW(),
       'RD-A department document explicitly granted to RD-B for Phase 1 E2E', 2,
       '{"accessScope":"DepartmentExclusive","owningDepartment":"RD-A","sharedTechnicalApproved":false,"allowedDepartments":["RD-B"],"allowedAccounts":[],"isRevoked":false,"revokedAt":null}'
WHERE NOT EXISTS (SELECT 1 FROM approval_audit_events WHERE submission_id = '$DocDeptGrantId' AND source_module_code = 'km-document-access-policy');

INSERT INTO km_integration_outbox (id, event_id, event_type, source_system, source_entity_type, source_entity_id, document_id, version, file_name, content_type, size_bytes, committed_at, status, retry_count, created_at, updated_at)
SELECT '11000003-0009-4000-8000-000000000003', '$grantJobId', 'DocumentLibraryFileUploaded', 'CSIT', 'DocumentLibraryFile', '$DocDeptGrantId', '$DocDeptGrantId', 1, '$grantFile', 'application/pdf', $($grantMeta.Size), NOW(), 'Pending', 0, NOW(), NOW()
WHERE NOT EXISTS (SELECT 1 FROM km_integration_outbox WHERE document_id = '$DocDeptGrantId' AND version = 1);

-- 4) SYNTH-TR-CSIT-01 (TestReport, CSIT, DepartmentExclusive)
INSERT INTO module_records (id, module_id, record_no, name, status, progress, department, request_department, request_applicant, created_at, updated_at)
VALUES ('$trCsitRecId', '$VerificationModuleId', 'SYNTH-P1-VR-CSIT-01', 'SYNTH-CPE-CSIT-X1 Baseline Validation', 'Open', 100, 'DA40', 'CSIT', 'synth_user_csit_staff', NOW(), NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO verification_applications (id, application_no, module_code, applicant_account, applicant_name, applicant_email, department, project_name, product_model, status, module_record_id, accepted_at, processed_by, processed_at, created_at, updated_at)
VALUES ('$trCsitAppId', 'SYNTH-P1-APP-CSIT-01', 'verification', 'synth_user_csit_staff', 'SYNTH-USER-CSIT-STAFF', 'synth_user_csit_staff@askey.com', 'CSIT', 'SYNTH-CPE-CSIT-X1 Baseline Validation', 'SYNTH-CPE-CSIT-X1', 'Accepted', '$trCsitRecId', NOW(), 'synth_user_csit_admin', NOW(), NOW(), NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO module_record_cases (id, record_id, case_no, name, status, sort_order, is_draft, created_at, updated_at)
VALUES ('$trCsitCaseId', '$trCsitRecId', 'SYNTH-CASE-CSIT-01', 'Wi-Fi 7 6GHz Chamber Baseline', 'Open', 1, FALSE, NOW(), NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO module_record_tasks (id, case_id, task_no, name, status, progress, model_name, created_at, updated_at)
VALUES ('$trCsitTaskId', '$trCsitCaseId', 'SYNTH-TASK-CSIT-01', '320MHz DL Throughput and EVM', 'Completed', 100, 'SYNTH-CPE-CSIT-X1', NOW(), NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO module_case_files (id, record_id, case_id, case_no, task_id, task_no, file_name, file_path, content_type, file_size, upload_emp, created_at, document_id, version_no, file_kind, review_status, reviewed_at, reviewed_by, is_final, finalized_at, finalized_by, sha256, updated_at, is_raw_data_exported, raw_data_exported_at)
VALUES ('$TrCsitEntityId', '$trCsitRecId', '$trCsitCaseId', 'SYNTH-CASE-CSIT-01', '$trCsitTaskId', 'SYNTH-TASK-CSIT-01', '$trCsitFile', '$trDirEsc', 'application/pdf', $($trCsitMeta.Size), 'synth_user_csit_staff', NOW(), '$TrCsitDocId', 1, 'TestReport', 'Approved', NOW(), 'synth_user_csit_admin', TRUE, NOW(), 'synth_user_csit_admin', '$($trCsitMeta.Sha256)', NOW(), TRUE, NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO km_integration_outbox (id, event_id, event_type, source_system, source_entity_type, source_entity_id, document_id, version, project_id, case_id, task_id, file_name, content_type, size_bytes, committed_at, status, retry_count, created_at, updated_at)
SELECT '11000004-0009-4000-8000-000000000004', '11000004-000a-4000-8000-000000000004', 'TestReportCommitted', 'CSIT', 'TestReport', '$TrCsitEntityId', '$TrCsitDocId', 1, '$trCsitRecId', '$trCsitCaseId', '$trCsitTaskId', '$trCsitFile', 'application/pdf', $($trCsitMeta.Size), NOW(), 'Pending', 0, NOW(), NOW()
WHERE NOT EXISTS (SELECT 1 FROM km_integration_outbox WHERE document_id = '$TrCsitDocId' AND version = 1);

-- 5) SYNTH-TR-RDA-01 (TestReport, RD-A, DepartmentExclusive)
INSERT INTO module_records (id, module_id, record_no, name, status, progress, department, request_department, request_applicant, created_at, updated_at)
VALUES ('$trRdaRecId', '$VerificationModuleId', 'SYNTH-P1-VR-RDA-01', 'SYNTH-RDA-ROUTER-A9 Validation', 'Open', 100, 'DA40', 'RD-A', 'synth_user_rda_eng', NOW(), NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO verification_applications (id, application_no, module_code, applicant_account, applicant_name, applicant_email, department, project_name, product_model, status, module_record_id, accepted_at, processed_by, processed_at, created_at, updated_at)
VALUES ('$trRdaAppId', 'SYNTH-P1-APP-RDA-01', 'verification', 'synth_user_rda_eng', 'SYNTH-USER-RDA-ENG', 'synth_user_rda_eng@askey.com', 'RD-A', 'SYNTH-RDA-ROUTER-A9 Validation', 'SYNTH-RDA-ROUTER-A9', 'Accepted', '$trRdaRecId', NOW(), 'synth_user_csit_admin', NOW(), NOW(), NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO module_record_cases (id, record_id, case_no, name, status, sort_order, is_draft, created_at, updated_at)
VALUES ('$trRdaCaseId', '$trRdaRecId', 'SYNTH-CASE-RDA-01', 'RD-A Thermal & Throughput Stress', 'Open', 1, FALSE, NOW(), NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO module_record_tasks (id, case_id, task_no, name, status, progress, model_name, created_at, updated_at)
VALUES ('$trRdaTaskId', '$trRdaCaseId', 'SYNTH-TASK-RDA-01', '320MHz DL Throughput and EVM RCA', 'Completed', 100, 'SYNTH-RDA-ROUTER-A9', NOW(), NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO module_case_files (id, record_id, case_id, case_no, task_id, task_no, file_name, file_path, content_type, file_size, upload_emp, created_at, document_id, version_no, file_kind, review_status, reviewed_at, reviewed_by, is_final, finalized_at, finalized_by, sha256, updated_at, is_raw_data_exported, raw_data_exported_at)
VALUES ('$TrRdaEntityId', '$trRdaRecId', '$trRdaCaseId', 'SYNTH-CASE-RDA-01', '$trRdaTaskId', 'SYNTH-TASK-RDA-01', '$trRdaFile', '$trDirEsc', 'application/pdf', $($trRdaMeta.Size), 'synth_user_csit_staff', NOW(), '$TrRdaDocId', 1, 'TestReport', 'Approved', NOW(), 'synth_user_csit_admin', TRUE, NOW(), 'synth_user_csit_admin', '$($trRdaMeta.Sha256)', NOW(), TRUE, NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO km_integration_outbox (id, event_id, event_type, source_system, source_entity_type, source_entity_id, document_id, version, project_id, case_id, task_id, file_name, content_type, size_bytes, committed_at, status, retry_count, created_at, updated_at)
SELECT '11000005-0009-4000-8000-000000000005', '11000005-000a-4000-8000-000000000005', 'TestReportCommitted', 'CSIT', 'TestReport', '$TrRdaEntityId', '$TrRdaDocId', 1, '$trRdaRecId', '$trRdaCaseId', '$trRdaTaskId', '$trRdaFile', 'application/pdf', $($trRdaMeta.Size), NOW(), 'Pending', 0, NOW(), NOW()
WHERE NOT EXISTS (SELECT 1 FROM km_integration_outbox WHERE document_id = '$TrRdaDocId' AND version = 1);

-- 6) SYNTH-TR-RDB-01 (TestReport, RD-B, DepartmentExclusive)
INSERT INTO module_records (id, module_id, record_no, name, status, progress, department, request_department, request_applicant, created_at, updated_at)
VALUES ('$trRdbRecId', '$VerificationModuleId', 'SYNTH-P1-VR-RDB-01', 'SYNTH-RDB-SMALLCELL-B7 Validation', 'Open', 100, 'DA40', 'RD-B', 'synth_user_rdb_eng', NOW(), NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO verification_applications (id, application_no, module_code, applicant_account, applicant_name, applicant_email, department, project_name, product_model, status, module_record_id, accepted_at, processed_by, processed_at, created_at, updated_at)
VALUES ('$trRdbAppId', 'SYNTH-P1-APP-RDB-01', 'verification', 'synth_user_rdb_eng', 'SYNTH-USER-RDB-ENG', 'synth_user_rdb_eng@askey.com', 'RD-B', 'SYNTH-RDB-SMALLCELL-B7 Validation', 'SYNTH-RDB-SMALLCELL-B7', 'Accepted', '$trRdbRecId', NOW(), 'synth_user_csit_admin', NOW(), NOW(), NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO module_record_cases (id, record_id, case_no, name, status, sort_order, is_draft, created_at, updated_at)
VALUES ('$trRdbCaseId', '$trRdbRecId', 'SYNTH-CASE-RDB-01', 'RD-B 5G NR n78 & Wi-Fi 7 Benchmark', 'Open', 1, FALSE, NOW(), NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO module_record_tasks (id, case_id, task_no, name, status, progress, model_name, created_at, updated_at)
VALUES ('$trRdbTaskId', '$trRdbCaseId', 'SYNTH-TASK-RDB-01', '320MHz DL Throughput and n78 ACLR', 'Completed', 100, 'SYNTH-RDB-SMALLCELL-B7', NOW(), NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO module_case_files (id, record_id, case_id, case_no, task_id, task_no, file_name, file_path, content_type, file_size, upload_emp, created_at, document_id, version_no, file_kind, review_status, reviewed_at, reviewed_by, is_final, finalized_at, finalized_by, sha256, updated_at, is_raw_data_exported, raw_data_exported_at)
VALUES ('$TrRdbEntityId', '$trRdbRecId', '$trRdbCaseId', 'SYNTH-CASE-RDB-01', '$trRdbTaskId', 'SYNTH-TASK-RDB-01', '$trRdbFile', '$trDirEsc', 'application/pdf', $($trRdbMeta.Size), 'synth_user_csit_staff', NOW(), '$TrRdbDocId', 1, 'TestReport', 'Approved', NOW(), 'synth_user_csit_admin', TRUE, NOW(), 'synth_user_csit_admin', '$($trRdbMeta.Sha256)', NOW(), TRUE, NOW())
ON CONFLICT (id) DO NOTHING;

INSERT INTO km_integration_outbox (id, event_id, event_type, source_system, source_entity_type, source_entity_id, document_id, version, project_id, case_id, task_id, file_name, content_type, size_bytes, committed_at, status, retry_count, created_at, updated_at)
SELECT '11000006-0009-4000-8000-000000000006', '11000006-000a-4000-8000-000000000006', 'TestReportCommitted', 'CSIT', 'TestReport', '$TrRdbEntityId', '$TrRdbDocId', 1, '$trRdbRecId', '$trRdbCaseId', '$trRdbTaskId', '$trRdbFile', 'application/pdf', $($trRdbMeta.Size), NOW(), 'Pending', 0, NOW(), NOW()
WHERE NOT EXISTS (SELECT 1 FROM km_integration_outbox WHERE document_id = '$TrRdbDocId' AND version = 1);
"@

    # Ensure AllowedDocumentIds is loaded into the active CSIT DEV process BEFORE inserting any Pending outbox rows
    Update-DevWhitelist -AddIds $Phase1AllowedDocIds
    Invoke-Psql $sqlDocs | Out-Null
    Write-Host 'SYNTHETIC_DOCUMENTS_PROVISIONED count=6'
}

function Show-Status {
    $sql = @"
\echo '=== SYNTHETIC USERS IN CSIT DEV ==='
SELECT identity_user_id, account, display_name, department, is_admin FROM users WHERE account LIKE 'synth_user_%' ORDER BY account;
\echo '=== SYNTHETIC OUTBOX STATUS ==='
SELECT id, document_id, version, source_entity_type, file_name, status, km_job_id, last_error_code, left(coalesce(last_error_message,''), 140) AS err, updated_at
FROM km_integration_outbox
WHERE document_id IN ('$DocSharedId','$DocInternalId','$DocDeptGrantId','$TrCsitDocId','$TrRdaDocId','$TrRdbDocId')
ORDER BY document_id, version;
\echo '=== SYNTHETIC ACL AUDIT EVENTS ==='
SELECT submission_id, source_menu_code, action, attempt_number AS perm_ver, left(details, 180) AS details, occurred_at
FROM approval_audit_events
WHERE source_module_code = 'km-document-access-policy'
  AND submission_id IN ('$DocSharedId','$DocInternalId','$DocDeptGrantId','$TrCsitDocId','$TrRdaDocId','$TrRdbDocId')
ORDER BY submission_id, attempt_number;
"@
    Invoke-Psql $sql | ForEach-Object { Write-Host $_ }
}

function Invoke-RetryTestReports {
    Write-Host '=== RETRYING FAILED PHASE 1 SYNTHETIC TEST REPORTS (after KM enables v1/ingestion-jobs) ==='
    $sql = @"
UPDATE km_integration_outbox
SET status = 'Pending',
    retry_count = 0,
    next_retry_at = NULL,
    lease_token = NULL,
    lease_expires_at = NULL,
    last_error_code = NULL,
    last_error_message = NULL,
    updated_at = NOW()
WHERE document_id IN ('$TrCsitDocId','$TrRdaDocId','$TrRdbDocId')
  AND source_entity_type = 'TestReport'
  AND status = 'Failed';
"@
    Invoke-Psql $sql | Out-Null
    Write-Host 'RETRY_TEST_REPORTS_QUEUED'
    Show-Status
}

function Invoke-MutateVersionV2 {
    Write-Host '=== MUTATION: General Document V1 -> V2 Replacement (SYNTH-DOC-SHARED-01) ==='
    $v2File = 'SYNTH-KM-ISO-DOC-SHARED-01-v2.pdf'
    $v2Rel = "SYNTH_KM_P1\Documents\$v2File"
    $v2Meta = New-SyntheticPdf (Join-Path $nasRoot $v2Rel) @(
        'SYNTHETIC KM PHASE 1 SHARED TECHNICAL KNOWLEDGE DOCUMENT V2 (NON-PRODUCTION)',
        'Document Code: SYNTH-DOC-SHARED-01 | Version: 2 (Supersedes V1)',
        'Unique Search Keyword: KW_SYNTH_P1_SHARED_WIFI7_MLO_V2_2026',
        'Owning Department: CSIT | Access Scope: SharedTechnical (Explicitly Approved)',
        'Updated 320 MHz MLO Target DL Throughput Baseline: 6150.0 Mbps',
        'Notice: V2 replacement for lifecycle verification; V1 must become Superseded.'
    )
    $v2JobId = '11000001-0023-4000-8000-000000000001'
    $v2RelEsc = $v2Rel.Replace("'", "''")
    $sql = @"
INSERT INTO document_files (id, document_id, version, supersedes_file_id, folder_id, original_file_name, standard_file_name, content_type, uploaded_by, uploaded_at, file_size, sha256, relative_path, storage_area)
VALUES ('$DocSharedV2Id', '$DocSharedId', 2, '$DocSharedId', '$L3FolderId', '$v2File', 'DOC-$DocSharedV2Id-$v2File', 'application/pdf', 'synth_user_csit_staff', NOW(), $($v2Meta.Size), '$($v2Meta.Sha256)', '$v2RelEsc', 'Library')
ON CONFLICT (id) DO NOTHING;

INSERT INTO document_processing_jobs (id, document_file_id, status, attempt_count, created_at, updated_at, archive_status, archive_attempt_count, archive_sha256, archived_at)
VALUES ('$v2JobId', '$DocSharedV2Id', 'Pending', 0, NOW(), NOW(), 'Completed', 1, '$($v2Meta.Sha256)', NOW())
ON CONFLICT (document_file_id) DO NOTHING;

INSERT INTO approval_audit_events (id, submission_id, source_menu_code, source_module_code, action, actor_account, occurred_at, reason)
SELECT '11000001-0027-4000-8000-000000000001', '$DocSharedV2Id', 'document-library', 'document-library', 'ApprovalBypassed', 'synth_user_csit_admin', NOW(), 'Synthetic Phase 1 V2 lifecycle test'
WHERE NOT EXISTS (SELECT 1 FROM approval_audit_events WHERE id = '11000001-0027-4000-8000-000000000001');

INSERT INTO km_integration_outbox (id, event_id, event_type, source_system, source_entity_type, source_entity_id, document_id, version, file_name, content_type, size_bytes, committed_at, status, retry_count, created_at, updated_at)
SELECT '11000001-0029-4000-8000-000000000001', '$v2JobId', 'DocumentLibraryFileUploaded', 'CSIT', 'DocumentLibraryFile', '$DocSharedV2Id', '$DocSharedId', 2, '$v2File', 'application/pdf', $($v2Meta.Size), NOW(), 'Pending', 0, NOW(), NOW()
WHERE NOT EXISTS (SELECT 1 FROM km_integration_outbox WHERE document_id = '$DocSharedId' AND version = 2);
"@
    Update-DevWhitelist -AddIds @($DocSharedV2Id)
    Invoke-Psql $sql | Out-Null
    Write-Host "MUTATE_V2_QUEUED documentId=$DocSharedId v2FileId=$DocSharedV2Id"
}

function Invoke-MutateRevokeGrant {
    Write-Host '=== MUTATION: Revoke RD-B Grant on SYNTH-DOC-DEPT-GRANT-01 ==='
    $sql = @"
WITH next_ver AS (
  SELECT COALESCE(MAX(attempt_number), 1) + 1 AS v
  FROM approval_audit_events
  WHERE submission_id = '$DocDeptGrantId' AND source_module_code = 'km-document-access-policy'
)
INSERT INTO approval_audit_events (id, submission_id, source_menu_code, source_module_code, action, actor_account, occurred_at, reason, attempt_number, details)
SELECT gen_random_uuid(), '$DocDeptGrantId', 'DocumentLibraryFile', 'km-document-access-policy', 'DocumentAccessPolicyUpdated', 'synth_user_csit_admin', NOW(),
       'Revoked RD-B cross-department grant during Phase 1 lifecycle test', v,
       '{"accessScope":"DepartmentExclusive","owningDepartment":"RD-A","sharedTechnicalApproved":false,"allowedDepartments":[],"allowedAccounts":[],"isRevoked":false,"revokedAt":null}'
FROM next_ver;
"@
    Invoke-Psql $sql | Out-Null
    Write-Host "MUTATE_REVOKE_GRANT_APPLIED documentId=$DocDeptGrantId"
}

function Invoke-MutatePolicyChange {
    $actionName = if ($RevokePolicy) { 'DocumentAccessPolicyRevoked' } else { 'DocumentAccessPolicyUpdated' }
    $details = if ($RevokePolicy) {
        '{"accessScope":"SharedTechnical","owningDepartment":"CSIT","sharedTechnicalApproved":false,"allowedDepartments":[],"allowedAccounts":[],"isRevoked":true,"revokedAt":"' + (Get-Date).ToUniversalTime().ToString('o') + '"}'
    } else {
        '{"accessScope":"CsitInternal","owningDepartment":"CSIT","sharedTechnicalApproved":false,"allowedDepartments":[],"allowedAccounts":[],"isRevoked":false,"revokedAt":null}'
    }
    $sql = @"
WITH next_ver AS (
  SELECT COALESCE(MAX(attempt_number), 1) + 1 AS v
  FROM approval_audit_events
  WHERE submission_id = '$DocSharedId' AND source_module_code = 'km-document-access-policy'
)
INSERT INTO approval_audit_events (id, submission_id, source_menu_code, source_module_code, action, actor_account, occurred_at, reason, attempt_number, details)
SELECT gen_random_uuid(), '$DocSharedId', 'DocumentLibraryFile', 'km-document-access-policy', '$actionName', 'synth_user_csit_admin', NOW(),
       'Phase 1 lifecycle policy mutation test', v, '$details'
FROM next_ver;
"@
    Invoke-Psql $sql | Out-Null
    Write-Host "MUTATE_POLICY_CHANGE_APPLIED documentId=$DocSharedId action=$actionName"
}

function Invoke-MutateDisableIdentity {
    $spec = $SyntheticUsers | Where-Object { $_.Account -eq $TargetAccount } | Select-Object -First 1
    if (-not $spec) { throw "TargetAccount '$TargetAccount' is not a recognized synthetic Phase 1 account." }
    $acc = Get-AllSharedIdentityAccounts | Where-Object { $_.account.ToLowerInvariant() -eq $TargetAccount.ToLowerInvariant() } | Select-Object -First 1
    if (-not $acc) { throw "Synthetic account '$TargetAccount' not found in Shared Identity DEV." }
    $newStatus = if ($Reenable) { 'Active' } else { 'Disabled' }
    $tok = Get-ProvisioningToken 'identity.accounts.manage'
    $body = @{
        employeeNo          = $spec.EmpNo
        displayName         = $spec.Code
        department          = $spec.Dept
        teamCode            = $spec.Team
        position            = $spec.Pos
        email               = $spec.Email
        extension           = '9001'
        csitRole            = $spec.Role
        dataAccessLevel     = $spec.Access
        accountStatus       = $newStatus
        actorIdentityUserId = $adminActorSubject
        correlationId       = [guid]::NewGuid().ToString('D')
    } | ConvertTo-Json -Depth 4
    $res = Invoke-RestMethod -Method Put -Uri "$authority/internal/management/csit/accounts/$($acc.identityUserId)" `
        -Headers @{ Authorization = "Bearer $tok" } -ContentType 'application/json' -Body $body
    Write-Host "MUTATE_IDENTITY_STATUS account=$TargetAccount sub=$($acc.identityUserId) status=$newStatus secVer=$($res.securityVersion) authVer=$($res.authorizationVersion)"
}

function Invoke-MutateDeleteDocument {
    Write-Host '=== MUTATION: Initiate Formal Document Deletion Hold & KM Deletion Dispatch (SYNTH-DOC-DEPT-GRANT-01) ==='
    $delJobId = [guid]::NewGuid().ToString('D')
    $sql = @"
INSERT INTO document_file_deletion_jobs (id, document_file_id, document_id, version, original_file_name, storage_area, relative_path, sha256, requested_by, requested_at, status, attempt_count, updated_at)
SELECT '$delJobId', id, document_id, version, original_file_name, storage_area, relative_path, sha256, 'synth_user_csit_admin', NOW(), 'Pending', 0, NOW()
FROM document_files
WHERE id = '$DocDeptGrantId'
  AND NOT EXISTS (SELECT 1 FROM document_file_deletion_jobs WHERE document_file_id = '$DocDeptGrantId');
"@
    Invoke-Psql $sql | Out-Null
    Write-Host "MUTATE_DELETE_QUEUED documentFileId=$DocDeptGrantId deletionJobId=$delJobId"
}

function Invoke-MutateDuplicateOutOfOrder {
    Write-Host '=== MUTATION: Duplicate & Out-Of-Order Event Verification Plan ==='
    Write-Host "Duplicate/out-of-order test uses deterministic permissionVersion sequence on $DocSharedId (replaying current permissionVersion and older revision via KM metadata-change/ACL consumer idempotency check)."
    Show-Status
}

function Invoke-Cleanup {
    Write-Host '=== CLEANUP: Removing ONLY Phase 1 Synthetic Resources ==='
    $idsSql = "'$DocSharedId','$DocSharedV2Id','$DocInternalId','$DocDeptGrantId','$TrCsitDocId','$TrCsitEntityId','$TrRdaDocId','$TrRdaEntityId','$TrRdbDocId','$TrRdbEntityId'"
    $sql = @"
DELETE FROM km_metadata_change_callbacks WHERE change_id IN (SELECT change_id FROM km_metadata_changes WHERE document_id IN ($idsSql));
DELETE FROM km_metadata_changes WHERE document_id IN ($idsSql);
DELETE FROM km_analysis_review_revisions WHERE analysis_result_id IN (SELECT id FROM km_document_analysis_results WHERE document_id IN ($idsSql));
DELETE FROM km_document_analysis_results WHERE document_id IN ($idsSql);
DELETE FROM km_analysis_callback_receipts WHERE outbox_id IN (SELECT id FROM km_integration_outbox WHERE document_id IN ($idsSql));
DELETE FROM km_integration_outbox WHERE document_id IN ($idsSql);
DELETE FROM document_file_deletion_callbacks WHERE deletion_job_id IN (SELECT id FROM document_file_deletion_jobs WHERE document_file_id IN ($idsSql));
DELETE FROM document_file_deletion_jobs WHERE document_file_id IN ($idsSql);
DELETE FROM document_processing_callbacks WHERE document_processing_job_id IN (SELECT id FROM document_processing_jobs WHERE document_file_id IN ($idsSql));
DELETE FROM document_processing_jobs WHERE document_file_id IN ($idsSql);
DELETE FROM document_files WHERE id IN ($idsSql) OR document_id IN ($idsSql);
DELETE FROM equipment_file_deletion_callbacks WHERE deletion_job_id IN (SELECT id FROM equipment_file_deletion_jobs WHERE apparatus_file_id = '$DocInternalId');
DELETE FROM equipment_file_deletion_jobs WHERE apparatus_file_id = '$DocInternalId';
DELETE FROM apparatus_files WHERE "Id" = '$DocInternalId';
DELETE FROM module_case_files WHERE id IN ('$TrCsitEntityId','$TrRdaEntityId','$TrRdbEntityId');
DELETE FROM module_record_tasks WHERE id IN ('11000004-0005-4000-8000-000000000004','11000005-0005-4000-8000-000000000005','11000006-0005-4000-8000-000000000006');
DELETE FROM module_record_cases WHERE id IN ('11000004-0004-4000-8000-000000000004','11000005-0004-4000-8000-000000000005','11000006-0004-4000-8000-000000000006');
DELETE FROM verification_applications WHERE id IN ('11000004-0006-4000-8000-000000000004','11000005-0006-4000-8000-000000000005','11000006-0006-4000-8000-000000000006');
DELETE FROM module_records WHERE id IN ('11000004-0003-4000-8000-000000000004','11000005-0003-4000-8000-000000000005','11000006-0003-4000-8000-000000000006');
DELETE FROM approval_audit_events WHERE submission_id IN ($idsSql);
DELETE FROM team_routings WHERE id = '$SynthRdbTeamRoutingId';
DELETE FROM system_options WHERE id = '$SynthRdbTeamOptionId';
DELETE FROM users WHERE account LIKE 'synth_user_%';
"@
    Invoke-Psql $sql | Out-Null

    # Remove ONLY synthetic Phase 1 NAS files
    $synthDir = Join-Path $nasRoot 'SYNTH_KM_P1'
    if (Test-Path -LiteralPath $synthDir) { Remove-Item -LiteralPath $synthDir -Recurse -Force }
    $internalPath = Join-Path $nasRoot "設備儀器管理\設備資訊\$EquipmentId\SYNTH-KM-ISO-DOC-INTERNAL-01.pdf"
    if (Test-Path -LiteralPath $internalPath) { Remove-Item -LiteralPath $internalPath -Force }

    # Disable synthetic accounts in Shared Identity DEV (safe idempotent deactivation)
    $all = Get-AllSharedIdentityAccounts
    $manageToken = $null
    foreach ($u in $SyntheticUsers) {
        $acc = $all | Where-Object { $_.account.ToLowerInvariant() -eq $u.Account } | Select-Object -First 1
        if ($acc -and $acc.accountStatus -ne 'Disabled') {
            if (-not $manageToken) { $manageToken = Get-ProvisioningToken 'identity.accounts.manage' }
            $body = @{
                employeeNo = $u.EmpNo; displayName = $u.Code; department = $u.Dept; teamCode = $u.Team
                position = $u.Pos; email = $u.Email; extension = '9001'; csitRole = $u.Role
                dataAccessLevel = $u.Access; accountStatus = 'Disabled'
                actorIdentityUserId = $adminActorSubject; correlationId = [guid]::NewGuid().ToString('D')
            } | ConvertTo-Json -Depth 4
            Invoke-RestMethod -Method Put -Uri "$authority/internal/management/csit/accounts/$($acc.identityUserId)" `
                -Headers @{ Authorization = "Bearer $manageToken" } -ContentType 'application/json' -Body $body | Out-Null
        }
    }

    Update-DevWhitelist -AddIds @() -RemoveIds ($Phase1AllowedDocIds + @($DocSharedV2Id))
    Write-Host 'CLEANUP_COMPLETE'
}

switch ($Action) {
    'Provision'                { Ensure-SyntheticIdentities; Ensure-SyntheticDocuments; Show-Status }
    'Status'                   { Show-Status }
    'RetryTestReports'         { Invoke-RetryTestReports }
    'MutateVersionV2'          { Invoke-MutateVersionV2 }
    'MutateRevokeGrant'        { Invoke-MutateRevokeGrant }
    'MutatePolicyChange'       { Invoke-MutatePolicyChange }
    'MutateDisableIdentity'    { Invoke-MutateDisableIdentity }
    'MutateDeleteDocument'     { Invoke-MutateDeleteDocument }
    'MutateDuplicateOutOfOrder'{ Invoke-MutateDuplicateOutOfOrder }
    'Cleanup'                  { Invoke-Cleanup }
}
