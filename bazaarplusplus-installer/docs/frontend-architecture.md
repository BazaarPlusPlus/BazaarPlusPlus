# Frontend Architecture

## Native Boundary

- `commandClient` in `src/api/commandClient.ts` selects the generated native adapter or Browser Preview once at module load. Feature hooks and workflows use `commandClient` directly; a workflow names the `CommandAdapter` methods it needs with `Pick<CommandAdapter, …>` rather than invoking Tauri command strings.
- `normalizeBackendError` in `src/api/nativeCommands.ts` preserves a valid `SemanticProblem` as structured code, parameters, and optional diagnostic. Presenters map that structure to localized copy; diagnostics are never the primary message.
- Preview defaults live in `src/api/previewDefaults.ts` and are reused by `createPreviewCommands` in `src/api/previewCommands.ts`, keeping browser-preview behavior at the adapter boundary.

## Workflow State

- `PageRefreshState` in `src/features/shared/pageState.ts` is the refresh-outcome vocabulary shared by the Install workflow, History List and Run Detail. Each workflow owns its loading state and request acceptance.
- `createHistoryListWorkflow` in `src/features/history/historyListWorkflow.ts` owns the History List's current page and filter, reads, range and action availability, out-of-range correction, and single-flight process recovery. Request identity rejects superseded reads; recovery completion refreshes the current page. History Thumbnail preparation has independent request identity and state (`pending`, `ready`, `unavailable`) and cannot fail the list; rows carry absolute thumbnail URLs built natively. `useHistoryPage` binds routing and subscription; disposal invalidates all pending publications and follow-up refreshes.
- `DefaultInstallWorkflow` in `src/features/install/installWorkflow.ts` owns the authoritative install snapshot, action single-flight, target-bearing confirmations, retry parameters, and primary-action derivation.
- `DefaultStreamWorkflow` in `src/features/stream/streamWorkflow.ts` owns service freshness, window, crop, and one-off capability states. React hooks create workflows once and bind lifecycle plus subscription rather than duplicating orchestration.
- About bootstrap uses the separate `AppBootstrapSnapshot` in `src/features/about/appBootstrap.ts` because packaged fallback data can remain usable while native provenance fails.

## Confirmations And Modals

- `createConfirmedOperationController` in `src/features/shared/confirmedOperation.ts` retains the target through confirmation, running, and failure; native work blocks dismissal; failure keeps retry state; success closes the operation.
- `createModalCoordinator` in `src/features/shared/modalCoordinator.ts` renders one registered dialog, orders sources by priority and FIFO, tolerates route-source unmount, and restores focus after the queue drains.
- `ConfirmDialog` in `src/components/ui/ConfirmDialog.tsx` consumes an explicit dismissal policy. Callers must represent whether work is blocked, detachable, or genuinely cancelable instead of presenting a cosmetic cancel action.

## Locale Boundary

The `zh` catalog and `MessageKey` type in `src/i18n/messages.ts` define the message-key set; `en` is typed against it. Workflow state stores semantic values, while translation happens during presentation so changing locale does not recreate native workflows. Updater-specific presentation belongs to [Updater](updater.md).
