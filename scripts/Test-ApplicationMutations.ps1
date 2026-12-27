param([switch]$Focus, [switch]$Desktop, [switch]$Chat, [switch]$Skills, [switch]$Inventory, [switch]$Destination, [switch]$Recovery, [switch]$Foreground, [switch]$Adaptive)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Split-Path $PSScriptRoot)).Path
$stage = Join-Path $root ('dist\qa-mutations-' + [guid]::NewGuid().ToString('N'))
$packages = (Resolve-Path -LiteralPath (Join-Path $root '.nuget\packages')).Path
$project = Join-Path $stage 'tests\Itachi.Tests\Itachi.Tests.csproj'
$specs = @(
    @('ApplicationDecision.cs', 'calls.GetArrayLength() != 1', 'calls.GetArrayLength() == 0', 'Selection_contract'),
    @('ApplicationDecision.cs', 'allowed.Contains(key, StringComparer.Ordinal)', 'true', 'Selection_contract'),
    @('ApplicationDecision.cs', 'data.EnumerateObject().Count() != 1', 'false', 'Reject_invalid_or_overprivileged_calls'),
    @('ApplicationDecision.cs', '("tool_calls" or "stop")', '("tool_calls" or "stop" or "length")', 'Selection_contract'),
    @('Assistant.cs', '_launches.Clear();', '', 'Concurrent_requests_share_one_task_until_turn_ends'),
    @('Assistant.cs', 'return once.Value;', 'return launch();', 'Concurrent_requests_share_one_task_until_turn_ends'),
    @('Voice\LiveTurns.cs', 'prior.Cancel();', '', 'Cancelled_live_result_never_speaks'),
    @('Voice\LiveTurns.cs', '!turn.IsCancellationRequested', 'true', 'Cancelled_live_result_never_speaks'),
    @('Voice\LiveTurns.cs', '&& sameSession', '&& true', 'Cancelled_live_result_never_speaks'),
    @('Voice\LiveTurns.cs', '&& !muted', '&& true', 'Cancelled_live_result_never_speaks'),
    @('Navigation.cs', 'Onscreen.Wanted(text) &&', 'true &&', 'Recorded_navigation_uses_the_same_path'),
    @('Assistant.cs', 'return "approve";', 'return "decline";', 'Complete_owner_answer'),
    @('Voice\LiveTurns.cs', '&& !configuredForLive', '&& true', 'Live_never_switches_to_windows_voice'),
    @('Tools.cs', 'Act("message.send",', 'Act("task.write",', 'Cognitive_whatsapp_reply_requires_single_use_approval'),
    @('Tools.cs', 'HandsService.ShortcutTarget(p)', '(HandsService.ApplicationTarget?)null', 'Cognitive_whatsapp_reply_requires_single_use_approval'),
    @('..\Itachi.Core\Guardian\Guardian.cs', 'if (r.Foreign && (cap.Risk >= Risk.Consequential || cap.Confirm))', 'if (false && (cap.Risk >= Risk.Consequential || cap.Confirm))', 'Prompt_injection_inside_chat_cannot_auto_send_or_exfiltrate'),
    @('..\Itachi.Core\Guardian\Guardian.cs', 'Mode == Autonomy.Autonomous &&', 'false &&', 'Cognitive_whatsapp_reply_requires_single_use_approval'),
    @('..\Itachi.Core\Guardian\Guardian.cs', '"message.send", Risk.Consequential, "send a chat message", Scoped: "app", Confirm: true', '"message.send", Risk.Consequential, "send a chat message", Scoped: "app", Confirm: false', 'Cognitive_whatsapp_reply_requires_single_use_approval'),
    @('..\Itachi.Core\Guardian\Guardian.cs', '"codex.task", Risk.Consequential, "delegate a workspace task to Codex", Scoped: "project", Confirm: true', '"codex.task", Risk.Consequential, "delegate a workspace task to Codex", Scoped: "project", Confirm: false', 'Cognitive_whatsapp_reply_requires_single_use_approval'),
    @('..\Itachi.Core\Mind\Sight.cs', '!foreign && !string.IsNullOrWhiteSpace(ownersWords)', 'true && !string.IsNullOrWhiteSpace(ownersWords)', 'Capability_risk_boundary_authorizes_any_natural_phrasing_while_blocking_foreign_and_grave_targets'),
    @('..\Itachi.Hands\Hands.cs', '(t.Selected || t.HasDetailHeading) && FitsName(recipient, t.Caption)', 'FitsName(recipient, t.Caption)', 'Recipient_guard_blocks_sending_into_wrong_open_conversation'),
    @('..\Itachi.Hands\ScreenVision.cs', 'bgra[p + 2] = MaskRed;', '', 'ScreenVision_privacy_mask_erases_password_pixels_before_jpeg_encoding'),
    @('..\Itachi.Hands\ScreenVision.cs', 'var imgCoord = normalized ? value * safeSize / 1000.0 : value;', 'var imgCoord = value;', 'ScreenVision_fit_and_coordinate_mapping_handle_dpi_and_negative_monitors'),
    @('..\Itachi.Hands\ScreenVision.cs', 'sameDirtyStreak >= policy.SpinnerStreak && elapsedMs() >= policy.SpinnerMinWaitMs', 'false', 'ScreenVision_settle_waits_for_quiet_ignores_caret_and_cuts_infinite_spinners'),
    @('Brain.cs', 'prevObj["content"] = "[Earlier window screenshot superseded by newer view.]";', 'prevObj["content"] = prevObj["content"];', 'Multimodal_think_compacts_earlier_screenshots_and_live_streams_jpeg_frame'),
    @('Tools.cs', '!thousandths && (px < 0 || py < 0 || px >= vf.ImageWidth || py >= vf.ImageHeight)', 'false', 'Mouse_action_validates_visual_frame_maps_coordinates_and_records_ledger'),
    @('..\Itachi.Hands\FieldTyping.cs', 'requestedText.StartsWith(existingValue, StringComparison.OrdinalIgnoreCase)', 'false', 'FieldTyping_strips_prefilled_prefixes_and_reports_truncation_and_formatting'),
    @('FlightPilot.cs', '(int)Math.Floor(coord / SpatialGridPx)', '(int)coord', 'FlightGuard_40px_grid_catches_near_clicks_oscillations_retypes_and_look_streaks'),
    @('FlightPilot.cs', 'if (_oscillations >= 3)', 'if (false)', 'FlightGuard_40px_grid_catches_near_clicks_oscillations_retypes_and_look_streaks'),
    @('Tools.cs', 'if (markedNew) run.Guard.RecordTaskCompleted();', 'if (false) run.Guard.RecordTaskCompleted();', 'WorkBoard_tracks_subtasks_rejects_secrets_and_resets_guard_for_batch_rows'),
    @('Brain.cs', 'HistoryCompactor.CompactObservations(msgs, observationCallIds);', '_ = observationCallIds.Count;', 'Cortex_compacts_older_screen_observations_keeping_two_newest_and_workboard_intact'),
    @('Connect\McpHub.cs', 'return $"[SET, {raw.Length} chars]";', 'return raw;', 'McpHub_parses_messy_configs_repairs_windows_launchers_and_runs_real_stdio_and_http_mcp_servers'),
    @('Connect\McpHub.cs', 'if (command.Length > 0 && command.Any(char.IsWhiteSpace) && !File.Exists(command.Trim(''"'')))', 'if (false)', 'McpHub_parses_messy_configs_repairs_windows_launchers_and_runs_real_stdio_and_http_mcp_servers'),
    @('Connect\McpHub.cs', 'if (!ev.StartsWith("[SET,", StringComparison.OrdinalIgnoreCase) && !ev.StartsWith("[RESOLVED", StringComparison.OrdinalIgnoreCase))', 'if (true)', 'McpHub_configure_preserves_existing_secrets_and_blocks_foreign_prompt_injection'),
    @('Tools.cs', 'var mcpModifyAllowed = !run.Foreign', 'var mcpModifyAllowed = true || !run.Foreign', 'McpHub_configure_preserves_existing_secrets_and_blocks_foreign_prompt_injection')
)
if ($Focus) {
    # Opt in only on the real incident PC, with its original ledger and browser open.
    $env:JARVIS_FOCUS_QA = (Resolve-Path -LiteralPath (Join-Path $root 'data')).Path
    $specs = @(
        @('Assistant.cs', 'completed = retainForTools ? words : "";', 'completed = "";', 'Delayed_native_tool_only_receives_the_current_order'),
        @('Assistant.cs', 'completed = retainForTools ? words : "";', 'completed = words;', 'Delayed_native_tool_only_receives_the_current_order'),
        @('Assistant.cs', 'words = completed = "";', 'words = "";', 'Delayed_native_tool_only_receives_the_current_order'),
        @('Tools.cs', '                run.Tainted = true;', '                run.Foreign = run.Tainted = true;', 'Recorded_delayed_clicks'),
        @('..\Itachi.Core\Mind\Sight.cs', '!foreign && !string.IsNullOrWhiteSpace(ownersWords)', 'true && !string.IsNullOrWhiteSpace(ownersWords)', 'Recorded_delayed_clicks'),
        @('..\Itachi.Hands\BrowserTabs.cs', 'var tabs = await Within(() => AllNativeTabs(w.Handle, c), 1800, c);', 'var tabs = w.Minimized ? null : await Within(() => AllNativeTabs(w.Handle, c), 1800, c);', 'Real_native_tools'),
        @('..\Itachi.Hands\Win.cs', 'if (Win.IsIconic(h)) Win.ShowWindow(h, 9);', 'if (Win.IsIconic(h)) return false;', 'Real_native_tools')
    )
}
if ($Desktop) {
    $env:JARVIS_WORKBOOK_QA = "1"
    $env:JARVIS_SCROLL_QA = "1"
    $specs = @(
        @('Voice\Conversation.cs', 'comparison.Compare(command, binding.Trim().TrimEnd', 'comparison.Compare(binding.Trim().TrimEnd(''.''), binding.Trim().TrimEnd', 'Desktop_exit_binding_is_exact'),
        @('Voice\LiveTurns.cs', 'response = 0;', '', 'Desktop_late_transcript'),
        @('Tools.cs', 'run.Foreign || topic.Length == 0', 'topic.Length == 0', 'Desktop_durable_note'),
        @('Tools.cs', '!owner.Contains(topic, StringComparison.OrdinalIgnoreCase)', 'false', 'Desktop_durable_note'),
        @('Tools.cs', 'run.Foreign || string.IsNullOrWhiteSpace(owner) || Onscreen.Denied(owner) || k.QuitApplication', 'string.IsNullOrWhiteSpace(owner) || Onscreen.Denied(owner) || k.QuitApplication', 'Desktop_quit_stops'),
        @('..\Itachi.Hands\Workbook.cs', 'sheet.Activate();', '', 'Desktop_sheets_and_horizontal'),
        @('..\Itachi.Hands\Workbook.cs', 'view.ScrollColumn = next;', 'view.ScrollColumn = position;', 'Desktop_sheets_and_horizontal'),
        @('..\Itachi.Hands\Sight.cs', '"up" => (0x020Au, 120)', '"up" => (0x020Au, -120)', 'Desktop_wheel_directions')
    )
}
if ($Chat) {
    $env:JARVIS_CHAT_QA = $root
    $specs = @(
        @('..\Itachi.Hands\ConversationPane.cs', 'current == draft.Address &&', 'true &&', 'ChatEvidence_reads_real_panes'),
        @('..\Itachi.Hands\ConversationPane.cs', 'value?.Replace("\r\n", "\n") == draft.Text', 'true', 'ChatEvidence_reads_real_panes'),
        @('Voice\Conversation.cs', 'Clean(expected) == Clean(spoken)', 'true', 'ChatEvidence_rejects_unverified'),
        @('..\Itachi.Hands\Workbook.cs', 'formula.IndexOfAny(', 'false && formula.IndexOfAny(', 'ChatEvidence_rejects_unverified'),
        @('..\Itachi.Core\Guardian\Guardian.cs', 'r.Origin == Origin.Owner && r.Named && !r.Foreign', 'r.Named && !r.Foreign', 'Cognitive_whatsapp_reply_requires_verified')
    )
}
if ($Skills) {
    $specs = @(
        @('SkillRuntime.cs', '!body.Contains(item.Evidence, StringComparison.Ordinal)', 'false', 'SkillSetup_checks_source'),
        @('SkillRuntime.cs', '|| !item.Evidence.Contains(version, StringComparison.Ordinal)', '|| false', 'SkillSetup_checks_source'),
        @('SkillRuntime.cs', 'at == 0 || !Token(source[at - 1])', 'true', 'SkillSetup_checks_source'),
        @('WorkbookRuntime.cs', 'and <= 16384', 'and <= 16385', 'SkillSetup_validates_new_workbook'),
        @('WorkbookRuntime.cs', '|| HandsService.LocalFormula(cell.Formula)', '|| true', 'SkillSetup_validates_new_workbook')
    )
}
if ($Inventory) {
    $env:JARVIS_INVENTORY_QA = (Resolve-Path -LiteralPath (Join-Path $root 'data')).Path
    $specs = @(
        @('Voice\Conversation.cs', 'facts.Equals(Content(spoken), StringComparison.OrdinalIgnoreCase)', 'true', 'Inventory_spoken_status'),
        @('ConversationTools.cs', 'run.LiveInventory && delivery != "lookup"', 'run.LiveInventory', 'Inventory_real_receipts'),
        @('Voice\LiveTurns.cs', 'if (!withheld &&', 'if (true &&', 'Inventory_interrupt_preserves'),
        @('Voice\LiveTurns.cs', 'finally { Advance(); }', 'finally { }', 'Inventory_interrupt_preserves'),
        @('Voice\LiveTurns.cs', ' AND id=(SELECT MAX(id) FROM turns)', '', 'Inventory_transcript_cannot_cross'),
        @('SkillSetup.cs', 'fresh = await Provision(kernel, new(guide, prior.Needs), true, false, c);', 'fresh = prior;', 'Inventory_real_receipts'),
        @('SkillSetup.cs', 'prior.Digest != plan.Digest', 'prior.Digest == plan.Digest', 'Inventory_real_receipts'),
        @('SkillRuntime.cs', 'return Result(false, "No se comprobó la sesión', 'return Result(true, "No se comprobó la sesión', 'Inventory_real_receipts')
    )
}
if ($Recovery) {
    $env:JARVIS_INVENTORY_QA = (Resolve-Path -LiteralPath (Join-Path $root 'data')).Path
    $specs = @(
        @('AccountSummary.cs', 'exit == 0 && result.Trim()', 'result.Trim()', 'Recovery_session_requires_explicit_success'),
        @('AccountSummary.cs', 'receipt.Checks.Any(x => x.Ready && !string.IsNullOrWhiteSpace(x.TestedTool))', 'receipt.Checks.Any(x => x.Ready)', 'Recovery_real_accounts_and_receipts'),
        @('Assistant.cs', 'if (turn != InstructionId || OwnerInstruction.Length == 0)', 'if (OwnerInstruction.Length == 0)', 'Recovery_minimize_is_bound'),
        @('Assistant.cs', 'return job.Value;', 'return perform();', 'Recovery_minimize_is_bound'),
        @('Voice\Conversation.cs', 'comparison.Compare(command, binding.Trim()', 'comparison.Compare(words, binding.Trim()', 'Desktop_exit_binding_is_exact')
    )
}
if ($Adaptive) {
    $specs = @(
        @('SkillDiscovery.cs', 'name is not "." and not ".." &&', 'true &&', 'Adaptive_validation'),
        @('SkillDiscovery.cs', '!InlineSearch.ContainsSecretOrPath(topic)', 'true', 'Adaptive_validation'),
        @('SkillDiscovery.cs', 'u.IsDefaultPort &&', 'true &&', 'Adaptive_validation'),
        @('SkillDiscovery.cs', 'u.Scheme == Uri.UriSchemeHttps', 'true', 'Adaptive_validation'),
        @('SkillDiscovery.cs', 'u.Query.Length == 0', 'true', 'Adaptive_validation')
    )
}
if ($Foreground) {
    $specs = @(
        @('..\Itachi.Hands\BrowserFocus.cs', 'actual.PathAndQuery == expected.PathAndQuery', 'true', 'Foreground_destination_requires_the_exact_page'),
        @('..\Itachi.Hands\BrowserFocus.cs', 'actual.IdnHost.Equals(expected.IdnHost, StringComparison.OrdinalIgnoreCase)', 'true', 'Foreground_destination_requires_the_exact_page'),
        @('..\Itachi.Hands\Daily.cs', 'caption.Equals(part, StringComparison.OrdinalIgnoreCase)', 'caption.Contains(part, StringComparison.OrdinalIgnoreCase)', 'Foreground_title_rejects_substrings'),
        @('..\Itachi.Hands\Win.cs', 'if (target.Pid == 0 || Own.Contains(target.Pid)) return false;', 'if (target.Pid == 0 || Own.Contains(target.Pid)) return true;', 'Foreground_cancel_before_dispatch')
    )
}
if ($Destination) {
    $env:JARVIS_BOUND_QA = (Resolve-Path -LiteralPath (Join-Path $root 'data')).Path
    $env:JARVIS_CODEX_CLI_QA = (Get-Command codex.exe).Source
    $specs = @(
        @('CodexDestination.cs', 'head.Trim() == "ref: refs/heads/develop"', 'true', 'CodexDestination_requires_development'),
        @('CodexDestination.cs', 'digest == Digest()', 'true', 'CodexDestination_resolves_only'),
        @('CodexDestination.cs', '!Same(Path.Combine(root, "data"), data)', 'false', 'CodexDestination_resolves_only'),
        @('CodexDestination.cs', '!Full(executableFolder).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)', 'false', 'CodexDestination_resolves_only'),
        @('CodexJobs.cs', 'info.ArgumentList.Add(target.Thread.ToString("D"));', 'info.ArgumentList.Add("--last");', 'CodexDestination_resolves_only'),
        @('CodexJobs.cs', '|| k.Settings.Get("codex.destinationDigest") != null', '|| false', 'CodexDestination_no_fallback')
    )
}
foreach ($dir in 'src\Itachi.Core','src\Itachi.Hands','src\Itachi.Service','tests\Itachi.Tests') {
    Get-ChildItem -LiteralPath (Join-Path $root $dir) -Recurse -File | Where-Object {
        $_.Extension -in '.cs','.csproj' -and $_.FullName -notmatch '\\(bin|obj)\\'
    } | ForEach-Object {
        $rel = $_.FullName.Substring($root.TrimEnd('\', '/').Length + 1)
        $dest = Join-Path $stage $rel
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
        Copy-Item -LiteralPath $_.FullName -Destination $dest
    }
}
foreach ($file in 'Directory.Build.props','assets\itachi.ico','src\Itachi.Shell\app.manifest') {
    $dest = Join-Path $stage $file
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $dest
}
dotnet restore $project --packages $packages --source $packages -p:NuGetAudit=false --nologo
if ($LASTEXITCODE) { throw 'No se pudo restaurar desde la caché local.' }
$filter = ($specs | ForEach-Object { 'FullyQualifiedName~ApplicationResolutionTests.' + $_[3] } | Sort-Object -Unique) -join '|'
dotnet test $project -c Release --no-restore --filter $filter --nologo
if ($LASTEXITCODE) { throw 'Error en la línea base.' }
$killed = 0
foreach ($row in $specs) {
    $file,$before,$after,$test = $row
    $path = Join-Path $stage ('src\Itachi.Service\' + $file)
    $source = [IO.File]::ReadAllText($path)
    if ($source.Split([string[]]@($before), [StringSplitOptions]::None).Length -ne 2) { throw "Mutación ambigua en $file" }
    try {
        [IO.File]::WriteAllText($path, $source.Replace($before,$after))
        $log = Join-Path $stage ("mutant-$killed.trx")
        $prevErr = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        dotnet test $project -c Release --no-restore --filter "FullyQualifiedName~ApplicationResolutionTests.$test" --logger "trx;LogFileName=$log" --nologo *> (Join-Path $stage "mutant-$killed.log")
        $status = $LASTEXITCODE
        $ErrorActionPreference = $prevErr
        if (!(Test-Path -LiteralPath $log)) { throw "No se ejecutó la mutación de $file" }
        [xml]$result = Get-Content -LiteralPath $log -Raw
        $failed = @($result.TestRun.Results.UnitTestResult | Where-Object { $_.outcome -eq 'Failed' -and $_.testName.Contains($test) })
        if (!$status -or !$failed.Count) { throw "Sobrevivió la mutación $before" }
        $killed++
        Write-Output "Detectada $killed / $($specs.Count) en $file ($test)"
    } finally { [IO.File]::WriteAllText($path,$source) }
}
Write-Output "Evidencia en $stage"
