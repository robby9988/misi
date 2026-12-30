using System.Globalization;

namespace Misi.Native.Core.Experience;

/// <summary>Resolved UI language of the native shell.</summary>
public enum AppLanguage
{
    ZhCn,
    EnUs,
}

/// <summary>
/// Chinese/English shell localization. Preference is <c>system</c>, <c>zh-CN</c> or <c>en-US</c>;
/// <c>system</c> maps any Chinese UI culture to zh-CN and everything else to en-US.
/// Lookups never throw: a missing key falls back to zh-CN and then to the key itself.
/// </summary>
public static class AppLocalization
{
    public const string SystemPreference = "system";
    public const string ZhCn = "zh-CN";
    public const string EnUs = "en-US";

    public static string NormalizePreference(string? preference)
    {
        var value = preference?.Trim() ?? string.Empty;
        if (value.Equals(ZhCn, StringComparison.OrdinalIgnoreCase) || value.Equals("zh", StringComparison.OrdinalIgnoreCase))
            return ZhCn;
        if (value.Equals(EnUs, StringComparison.OrdinalIgnoreCase) || value.Equals("en", StringComparison.OrdinalIgnoreCase))
            return EnUs;
        return SystemPreference;
    }

    /// <summary>Maps a UI culture name (e.g. <c>zh-TW</c>, <c>ja-JP</c>) to a shipped language.</summary>
    public static AppLanguage MapSystemLanguage(string? cultureName)
    {
        var name = cultureName?.Trim() ?? string.Empty;
        if (name.Equals("zh", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("zh-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("zh_", StringComparison.OrdinalIgnoreCase))
        {
            return AppLanguage.ZhCn;
        }
        return AppLanguage.EnUs;
    }

    public static AppLanguage Resolve(string? preference, string? systemCultureName) =>
        NormalizePreference(preference) switch
        {
            ZhCn => AppLanguage.ZhCn,
            EnUs => AppLanguage.EnUs,
            _ => MapSystemLanguage(systemCultureName),
        };

    public static AppLanguage ResolveForCurrentSystem(string? preference) =>
        Resolve(preference, SafeCurrentUiCultureName());

    public static string ToCultureName(AppLanguage language) => language == AppLanguage.EnUs ? EnUs : ZhCn;

    private static string SafeCurrentUiCultureName()
    {
        try { return CultureInfo.CurrentUICulture.Name; }
        catch (Exception) { return string.Empty; }
    }
}

/// <summary>Strongly typed keys for shell strings.</summary>
public static class AppStringKeys
{
    public const string HomeHeading = "home.heading";
    public const string PromptPlaceholder = "composer.placeholder";
    public const string PromptAccessibleName = "composer.accessibleName";
    public const string AddFiles = "composer.addFiles";
    public const string PickFiles = "composer.pickFiles";
    public const string PickFolder = "composer.pickFolder";
    public const string WorkspacePlaceholder = "composer.workspace";
    public const string ModelAndPermissions = "composer.modelAndPermissions";
    public const string SnapButton = "composer.snap";
    public const string VoiceButton = "composer.voice";
    public const string Send = "composer.send";
    public const string Stop = "composer.stop";
    public const string OpenDocuments = "shell.openDocuments";
    public const string StartupConnecting = "shell.startupConnecting";

    public const string NavHome = "nav.home";
    public const string NavScheduled = "nav.scheduled";
    public const string NavPending = "nav.pending";
    public const string NavExtensions = "nav.extensions";
    public const string NavDocuments = "nav.documents";
    public const string NavComputerAssist = "nav.computerAssist";
    public const string NavLibrary = "nav.library";
    public const string NavNotes = "nav.notes";
    public const string NavModels = "nav.models";
    public const string NavWorkspace = "nav.workspace";
    public const string TaskDetails = "tools.TaskDetails";
    public const string CloseTaskDetails = "tools.CloseTaskDetails";
    public const string QueueText = "tools.QueueText";
    public const string TaskQueue = "tools.TaskQueue";
    public const string TaskAccess = "tools.TaskAccess";
    public const string ReferenceAdded = "tools.ReferenceAdded";
    public const string SearchAllTools = "tools.search";
    public const string AllTools = "tools.all";
    public const string ToolCenter = "tools.ToolCenter";
    public const string TaskTools = "tools.TaskTools";
    public const string FileTools = "tools.FileTools";
    public const string CodeTools = "tools.CodeTools";
    public const string ExtensionTools = "tools.ExtensionTools";
    public const string AccountTools = "tools.AccountTools";
    public const string RefreshTool = "tools.RefreshTool";
    public const string NavPlugins = "nav.plugins";
    public const string NavUsage = "nav.usage";
    public const string NavTerminalShare = "nav.terminalShare";
    public const string NavGoals = "nav.goals";
    public const string NavSkills = "nav.skills";
    public const string NavMore = "nav.more";
    public const string NavSettings = "nav.settings";
    public const string NavAccount = "nav.account";
    public const string NavTheme = "nav.theme";
    public const string TitleToggleSidebar = "title.toggleSidebar";
    public const string TitleBack = "title.back";
    public const string TitleForward = "title.forward";
    public const string TitleAppMenu = "title.appMenu";

    public const string MenuNewTask = "menu.newTask";
    public const string MenuCommandPalette = "menu.commandPalette";
    public const string MenuTerminal = "menu.terminal";
    public const string MenuRefreshHistory = "menu.refreshHistory";
    public const string MenuModels = "menu.models";
    public const string MenuAccountNotifications = "menu.accountNotifications";
    public const string MenuSettings = "menu.settings";
    public const string MenuMultimodal = "menu.multimodal";
    public const string MenuPending = "menu.pending";
    public const string MenuLanguage = "menu.language";
    public const string LanguageSystem = "language.system";
    public const string LanguageZhCn = "language.zhCN";
    public const string LanguageEnUs = "language.enUS";
    public const string LanguageSaved = "language.saved";
    public const string LanguageSaveFailed = "language.saveFailed";
    public const string MenuShowOnboarding = "menu.showOnboarding";

    public const string TrayShow = "tray.show";
    public const string TrayHide = "tray.hide";
    public const string TrayNewTask = "tray.newTask";
    public const string TrayCloseToTray = "tray.closeToTray";
    public const string TrayExit = "tray.exit";
    public const string TrayCloseToTrayEnabled = "tray.closeToTrayEnabled";
    public const string TrayCloseToTrayDisabled = "tray.closeToTrayDisabled";

    public const string BackgroundNoticeTitle = "close.backgroundTitle";
    public const string BackgroundNoticeBody = "close.backgroundBody";
    public const string MinimizeToTray = "close.minimizeToTray";
    public const string QuitDirectly = "close.quitDirectly";
    public const string Cancel = "common.cancel";
    public const string QuitConfirmTitle = "quit.title";
    public const string QuitAnyway = "quit.anyway";
    public const string QuitActiveTasks = "quit.activeTasks";
    public const string QuitScheduledTasks = "quit.scheduledTasks";
    public const string QuitActiveAndScheduledTasks = "quit.activeAndScheduledTasks";
    public const string QuitUnknownTasks = "quit.unknownTasks";

    public const string RecoveryReconnect = "recovery.reconnect";
    public const string RecoveryOpenLogs = "recovery.openLogs";
    public const string RecoveryHealthy = "recovery.healthy";
    public const string RecoveryDisconnectedRetry = "recovery.disconnectedRetry";
    public const string RecoveryDisconnectedManual = "recovery.disconnectedManual";
    public const string RecoveryReconnectingAttempt = "recovery.reconnectingAttempt";
    public const string RecoveryRestarting = "recovery.restarting";
    public const string RecoveryFatal = "recovery.fatal";
    public const string RecoveryUnknown = "recovery.unknown";

    public const string DropRejectedHeader = "drop.rejectedHeader";
    public const string DropReasonEmpty = "drop.reason.empty";
    public const string DropReasonControl = "drop.reason.control";
    public const string DropReasonNotLocal = "drop.reason.notLocal";
    public const string DropReasonMissing = "drop.reason.missing";
    public const string DropReasonDirectory = "drop.reason.directory";
    public const string DropReasonLink = "drop.reason.link";
    public const string DropReasonTooLarge = "drop.reason.tooLarge";
    public const string DropReasonTooMany = "drop.reason.tooMany";
    public const string DropReasonDuplicate = "drop.reason.duplicate";
    public const string DropReadFailed = "drop.readFailed";
    public const string DropBusy = "drop.busy";

    public const string OnboardingTitle = "onboarding.title";
    public const string OnboardingIntro = "onboarding.intro";
    public const string OnboardingAccountTitle = "onboarding.accountTitle";
    public const string OnboardingAccountBody = "onboarding.accountBody";
    public const string OnboardingAccountAction = "onboarding.accountAction";
    public const string OnboardingVoiceTitle = "onboarding.voiceTitle";
    public const string OnboardingVoiceBody = "onboarding.voiceBody";
    public const string OnboardingSnapTitle = "onboarding.snapTitle";
    public const string OnboardingSnapBody = "onboarding.snapBody";
    public const string OnboardingTrayTitle = "onboarding.trayTitle";
    public const string OnboardingTrayBody = "onboarding.trayBody";
    public const string OnboardingTrayToggle = "onboarding.trayToggle";
    public const string OnboardingDropTitle = "onboarding.dropTitle";
    public const string OnboardingDropBody = "onboarding.dropBody";
    public const string OnboardingDone = "onboarding.done";
    public const string OnboardingLater = "onboarding.later";
    public const string OnboardingReopenHint = "onboarding.reopenHint";

    public const string StartupLoadingWorkspace = "shell.startupLoadingWorkspace";
    public const string StartupConnectionFailed = "shell.startupConnectionFailed";
    public const string StatusConnected = "status.connected";
    public const string StatusConnectionFailed = "status.connectionFailed";
    public const string StatusReconnecting = "status.reconnecting";
    public const string StatusDisconnected = "status.disconnected";
    public const string StartupConnectionFailedNotice = "shell.startupConnectionFailedNotice";
    public const string StartupDefaultWorkspaceFailed = "shell.startupDefaultWorkspaceFailed";
    public const string StartupModelCatalogFailed = "shell.startupModelCatalogFailed";
    public const string StartupHistoryFailed = "shell.startupHistoryFailed";
    public const string StartupAppearanceFailed = "shell.startupAppearanceFailed";
    public const string ServiceNotConnected = "shell.serviceNotConnected";
    public const string MoreDragHint = "nav.more.dragHint";
    public const string MorePinned = "nav.more.pinned";
    public const string MoreSearch = "nav.more.search";
    public const string MoreEmpty = "nav.more.empty";
    public const string MoreAvailable = "nav.more.available";
    public const string MorePin = "nav.more.pin";
    public const string MoreUnpin = "nav.more.unpin";
    public const string NavigationLoadFailed = "nav.loadFailed";
    public const string NavigationSaveFailed = "nav.saveFailed";
    public const string NavigationNoPending = "nav.noPending";

    public const string NativeTaskUnavailableRefreshTheList = "native.TaskUnavailableRefreshTheList";
    public const string NativeEdit = "native.Edit";
    public const string NativeFileAndSessionReferences = "native.FileAndSessionReferences";
    public const string NativeFilesAndVoice = "native.FilesAndVoice";
    public const string NativeAttachmentChip = "native.AttachmentChip";
    public const string NativeUploadingFilesAndSendingYourMessage = "native.UploadingFilesAndSendingYourMessage";
    public const string NativeUploadOrDeliveryUnconfirmedYourDraftIs = "native.UploadOrDeliveryUnconfirmedYourDraftIs";
    public const string NativeDeliveryUnconfirmedYourDraftIsSavedCheck = "native.DeliveryUnconfirmedYourDraftIsSavedCheck";
    public const string NativeRateMessage = "native.RateMessage";
    public const string NativeLoading = "native.Loading";
    public const string NativeSelectTheMessageByNumberUnderTask = "native.SelectTheMessageByNumberUnderTask";
    public const string NativeMessageFeedbackVerified = "native.MessageFeedbackVerified";
    public const string NativeCouldNotConfirmFeedbackReopenItTo = "native.CouldNotConfirmFeedbackReopenItTo";
    public const string NativeUploadFilesAndSend = "native.UploadFilesAndSend";
    public const string NativeUploadAndSend = "native.UploadAndSend";
    public const string NativeCancel = "native.Cancel";
    public const string NativeCodeAndReviews = "native.CodeAndReviews";
    public const string NativeTaskHistory = "native.TaskHistory";
    public const string NativeNewTask = "native.NewTask";
    public const string NativeTaskChangedSelectTheSkillAgain = "native.TaskChangedSelectTheSkillAgain";
    public const string NativeConnectionLostReopenTheTask = "native.ConnectionLostReopenTheTask";
    public const string NativeNameSyncInterruptedRefreshHistoryFromThe = "native.NameSyncInterruptedRefreshHistoryFromThe";
    public const string NativeDeny = "native.Deny";
    public const string NativeAllowOnce = "native.AllowOnce";
    public const string NativeConfirm = "native.Confirm";
    public const string NativeViewOutput = "native.ViewOutput";
    public const string NativeAddAWorkspaceFirst = "native.AddAWorkspaceFirst";
    public const string NativeImportInto = "native.ImportInto";
    public const string NativeSelectADeepseekChatExportUpTo = "native.SelectADeepseekChatExportUpTo";
    public const string NativeSelectZipFile = "native.SelectZipFile";
    public const string NativeImportChats = "native.ImportChats";
    public const string NativeSendToTheCurrentServiceAndCreate = "native.SendToTheCurrentServiceAndCreate";
    public const string NativeImport = "native.Import";
    public const string NativeFileIsEmptyOrExceedsTheSize = "native.FileIsEmptyOrExceedsTheSize";
    public const string NativeProcessed = "native.Processed";
    public const string NativeImporting = "native.Importing";
    public const string NativeAnImportIsInProgressTryAgain = "native.AnImportIsInProgressTryAgain";
    public const string NativeWorkspaceRemovedRefreshTheList = "native.WorkspaceRemovedRefreshTheList";
    public const string NativeNoChatsInArchive = "native.NoChatsInArchive";
    public const string NativeImportFailedCheckTheArchiveAndSupported = "native.ImportFailedCheckTheArchiveAndSupported";
    public const string NativeImportedSkippedOverLimit = "native.ImportedSkippedOverLimit";
    public const string NativeIncompleteResultsCheckTaskHistoryBeforeRetrying = "native.IncompleteResultsCheckTaskHistoryBeforeRetrying";
    public const string NativeTerminalCountChangedToRefreshTheList = "native.TerminalCountChangedToRefreshTheList";
    public const string NativeCheckSharingIdentity = "native.CheckSharingIdentity";
    public const string NativeIdentityVerified = "native.IdentityVerified";
    public const string NativeSignInExpired = "native.SignInExpired";
    public const string NativeThisRelayDoesNotSupportAuthentication = "native.ThisRelayDoesNotSupportAuthentication";
    public const string NativeIdentityUnverified = "native.IdentityUnverified";
    public const string NativeCheckTaskSharingPermissions = "native.CheckTaskSharingPermissions";
    public const string NativeSharingAllowed = "native.SharingAllowed";
    public const string NativeCheckTheRelayAndAccountPermissions = "native.CheckTheRelayAndAccountPermissions";
    public const string NativeAccessHistory = "native.AccessHistory";
    public const string NativeNoRecords = "native.NoRecords";
    public const string NativeClose = "native.Close";
    public const string NativeGuestPluginPermissions = "native.GuestPluginPermissions";
    public const string NativeAllowExtensionToCallAHostMethod = "native.AllowExtensionToCallAHostMethod";
    public const string NativeSessionNextensionNversionN = "native.SessionNextensionNversionN";
    public const string NativeRunNmethodNarguments = "native.RunNmethodNarguments";
    public const string NativeAllowThisCall = "native.AllowThisCall";
    public const string NativeLocalExtension = "native.LocalExtension";
    public const string NativeMeasureRegistryResponseTimesOnTheHost = "native.MeasureRegistryResponseTimesOnTheHost";
    public const string NativeCheckRegistries = "native.CheckRegistries";
    public const string NativeAwaitingResults = "native.AwaitingResults";
    public const string NativeProbesDisabledOrNoRegistriesAvailable = "native.ProbesDisabledOrNoRegistriesAvailable";
    public const string NativeFastestResponse = "native.FastestResponse";
    public const string NativeUnrecognizedRegistryAddress = "native.UnrecognizedRegistryAddress";
    public const string NativeWaitingForInventorySync = "native.WaitingForInventorySync";
    public const string NativeClientInspection = "native.ClientInspection";
    public const string NativePublishLocalCapabilities = "native.PublishLocalCapabilities";
    public const string NativeReplaceInspectionManifestsForAllClientsOn = "native.ReplaceInspectionManifestsForAllClientsOn";
    public const string NativeClearClientManifests = "native.ClearClientManifests";
    public const string NativeClearAllClientManifestsOnThisHost = "native.ClearAllClientManifestsOnThisHost";
    public const string NativeViewResponseStatus = "native.ViewResponseStatus";
    public const string NativeRunRequestChangedRefreshToReview = "native.RunRequestChangedRefreshToReview";
    public const string NativeRunWithdrawnRefreshToReview = "native.RunWithdrawnRefreshToReview";
    public const string NativeDisconnectedLocalExtensionsUnloadedReconnectAndRefresh = "native.DisconnectedLocalExtensionsUnloadedReconnectAndRefresh";
    public const string NativeNoDynamicExtensions = "native.NoDynamicExtensions";
    public const string NativeManageVersionsOnceATaskRegistersAn = "native.ManageVersionsOnceATaskRegistersAn";
    public const string NativeSessionCurrentTarget = "native.SessionCurrentTarget";
    public const string NativeActiveVersionRun = "native.ActiveVersionRun";
    public const string NativeStopExtension = "native.StopExtension";
    public const string NativeStopRunOfVersionsWillBeKept = "native.StopRunOfVersionsWillBeKept";
    public const string NativeViewClientSource = "native.ViewClientSource";
    public const string NativeLastAttempt = "native.LastAttempt";
    public const string NativeHostClient = "native.HostClient";
    public const string NativeNwaitingForService = "native.NwaitingForService";
    public const string NativeRejectRun = "native.RejectRun";
    public const string NativeRejectTheRequestToRunVersion = "native.RejectTheRequestToRunVersion";
    public const string NativeLoadedLocally = "native.LoadedLocally";
    public const string NativeApproveThisVersionAndRun = "native.ApproveThisVersionAndRun";
    public const string NativeLoadThisVersionLocally = "native.LoadThisVersionLocally";
    public const string NativeSwitchAndLoad = "native.SwitchAndLoad";
    public const string NativeRunAndLoad = "native.RunAndLoad";
    public const string NativeHostCodeWillRunAndMayReplace = "native.HostCodeWillRunAndMayReplace";
    public const string NativeTheCurrentRunMayBeReplaced = "native.TheCurrentRunMayBeReplaced";
    public const string NativeRequestN = "native.RequestN";
    public const string NativeApprovalAppliesOnlyToThisVersionRestricted = "native.ApprovalAppliesOnlyToThisVersionRestricted";
    public const string NativeNativeControlsUnloadWhenYouLeaveOr = "native.NativeControlsUnloadWhenYouLeaveOr";
    public const string NativeSwitchToThisVersion = "native.SwitchToThisVersion";
    public const string NativeRunThisVersion = "native.RunThisVersion";
    public const string NativeRunVersionOnTheHostThisMay = "native.RunVersionOnTheHostThisMay";
    public const string NativeDeleteExtension = "native.DeleteExtension";
    public const string NativeStopAndDeleteAllVersionsInSession = "native.StopAndDeleteAllVersionsInSession";
    public const string NativeLoadingTaskStatus = "native.LoadingTaskStatus";
    public const string NativeMarkAsRead = "native.MarkAsRead";
    public const string NativeMarkAsUnread = "native.MarkAsUnread";
    public const string NativeForThisTask = "native.ForThisTask";
    public const string NativeReadStatusChangedRefreshToVerify = "native.ReadStatusChangedRefreshToVerify";
    public const string NativeReadThroughTurn = "native.ReadThroughTurn";
    public const string NativeMarkedUnread = "native.MarkedUnread";
    public const string NativeReadTurnsCompleted = "native.ReadTurnsCompleted";
    public const string NativeLastTurnFailed = "native.LastTurnFailed";
    public const string NativeUnread = "native.Unread";
    public const string NativeRead = "native.Read";
    public const string NativeCannotLoadReadStatusRefreshToRetry = "native.CannotLoadReadStatusRefreshToRetry";
    public const string NativeReadStatusSyncInterruptedRefreshToRetry = "native.ReadStatusSyncInterruptedRefreshToRetry";
    public const string NativeLoadingToolResult = "native.LoadingToolResult";
    public const string NativeThisTaskInstanceDidNotRetainThe = "native.ThisTaskInstanceDidNotRetainThe";
    public const string NativeResultStreamEndedReopenItToCheck = "native.ResultStreamEndedReopenItToCheck";
    public const string NativeCouldNotLoadTheResultCloseAnd = "native.CouldNotLoadTheResultCloseAnd";
    public const string NativeUncategorized = "native.Uncategorized";
    public const string NativeTaskOutcome = "native.TaskOutcome";
    public const string NativeInstructionFollowing = "native.InstructionFollowing";
    public const string NativeInteraction = "native.Interaction";
    public const string NativeReliability = "native.Reliability";
    public const string NativeResourceUsage = "native.ResourceUsage";
    public const string NativeSecurityPrivacyAndPermissions = "native.SecurityPrivacyAndPermissions";
    public const string NativeOther = "native.Other";
    public const string NativeTaskFeedback = "native.TaskFeedback";
    public const string NativeEachSubmissionIsRecordedInTaskHistory = "native.EachSubmissionIsRecordedInTaskHistory";
    public const string NativeWriteFeedback = "native.WriteFeedback";
    public const string NativeTaskFeedbackVerified = "native.TaskFeedbackVerified";
    public const string NativeMessageRatingsUnavailableRefreshToRetry = "native.MessageRatingsUnavailableRefreshToRetry";
    public const string NativeTaskFeedbackText = "native.TaskFeedbackText";
    public const string NativeRequestTaskReview = "native.RequestTaskReview";
    public const string NativeAssistantMessage = "native.AssistantMessage";
    public const string NativeHelpful = "native.Helpful";
    public const string NativeUnhelpful = "native.Unhelpful";
    public const string NativeNfeedbackDetails = "native.NfeedbackDetails";
    public const string NativeRate = "native.Rate";
    public const string NativeEditOrWithdraw = "native.EditOrWithdraw";
    public const string NativeNoAssistantMessagesToRateOnThis = "native.NoAssistantMessagesToRateOnThis";
    public const string NativeToolResults = "native.ToolResults";
    public const string NativeViewLiveResult = "native.ViewLiveResult";
    public const string NativeLoadEarlierRecords = "native.LoadEarlierRecords";
    public const string NativeHelpfulText = "native.HelpfulText";
    public const string NativeUnhelpfulText = "native.UnhelpfulText";
    public const string NativeCategory = "native.Category";
    public const string NativeDetailsOptional = "native.DetailsOptional";
    public const string NativeSubmittingRequestsAReviewAndMayInclude = "native.SubmittingRequestsAReviewAndMayInclude";
    public const string NativeSubmitToSaveYourRatingAndComments = "native.SubmitToSaveYourRatingAndComments";
    public const string NativeMessageFeedback = "native.MessageFeedback";
    public const string NativeConfirmSubmission = "native.ConfirmSubmission";
    public const string NativeConfirmWithdrawal = "native.ConfirmWithdrawal";
    public const string NativeHostFileOrFolder = "native.HostFileOrFolder";
    public const string NativeEnterAFullPath = "native.EnterAFullPath";
    public const string NativeReferenceInMessage = "native.ReferenceInMessage";
    public const string NativeFileFolderOrSessionName = "native.FileFolderOrSessionName";
    public const string NativeFindFilesAndSessions = "native.FindFilesAndSessions";
    public const string NativeNoMatchingFiles = "native.NoMatchingFiles";
    public const string NativeReference = "native.Reference";
    public const string NativeOpenWith = "native.OpenWith";
    public const string NativeNoMatchingSessions = "native.NoMatchingSessions";
    public const string NativeReferenceSession = "native.ReferenceSession";
    public const string NativeOpenATaskToFindFilesAnd = "native.OpenATaskToFindFilesAnd";
    public const string NativeSelectAHostFolder = "native.SelectAHostFolder";
    public const string NativeReferenceThisFolder = "native.ReferenceThisFolder";
    public const string NativeCheckReferencePath = "native.CheckReferencePath";
    public const string NativeAddedToDraftReturnToTheWorkspace = "native.AddedToDraftReturnToTheWorkspace";
    public const string NativeTaskChangedOrSendingReopenFilesAnd = "native.TaskChangedOrSendingReopenFilesAnd";
    public const string NativeEnterAFullPathText = "native.EnterAFullPathText";
    public const string NativeThisHostCannotOpenDesktopApplications = "native.ThisHostCannotOpenDesktopApplications";
    public const string NativeTheHostAcceptedTheRequest = "native.TheHostAcceptedTheRequest";
    public const string NativeOpenWithDefaultApp = "native.OpenWithDefaultApp";
    public const string NativeShowInFolder = "native.ShowInFolder";
    public const string NativeDefaultApp = "native.DefaultApp";
    public const string NativeOpenWithText = "native.OpenWithText";
    public const string NativeBrowseEnteredDirectory = "native.BrowseEnteredDirectory";
    public const string NativeHomeFolder = "native.HomeFolder";
    public const string NativeUpOneLevel = "native.UpOneLevel";
    public const string NativeNewSubfolderName = "native.NewSubfolderName";
    public const string NativeNewFolder = "native.NewFolder";
    public const string NativeEnterASingleFolderName = "native.EnterASingleFolderName";
    public const string NativeConfirmNewFolder = "native.ConfirmNewFolder";
    public const string NativeCreate = "native.Create";
    public const string NativeCreatedAndOpened = "native.CreatedAndOpened";
    public const string NativeCreationUnconfirmedCheckTheParentFolder = "native.CreationUnconfirmedCheckTheParentFolder";
    public const string NativePartialListingEnterAFullPathTo = "native.PartialListingEnterAFullPathTo";
    public const string NativeOpenSelectedDirectory = "native.OpenSelectedDirectory";
    public const string NativeSelectADirectoryFirst = "native.SelectADirectoryFirst";
    public const string NativeEnterAValidCommentAndLineNumber = "native.EnterAValidCommentAndLineNumber";
    public const string NativeUnsupportedOnThisPlatform = "native.UnsupportedOnThisPlatform";
    public const string NativeOperationFailedCheckPermissionsAndRefresh = "native.OperationFailedCheckPermissionsAndRefresh";
    public const string NativeChangesUpdatedRefreshAndReviewAgain = "native.ChangesUpdatedRefreshAndReviewAgain";
    public const string NativeWriteStatusUnknownRefreshAndVerifyBefore = "native.WriteStatusUnknownRefreshAndVerifyBefore";
    public const string NativeSubmittedStatusWillUpdateAfterSync = "native.SubmittedStatusWillUpdateAfterSync";
    public const string NativeSubmittedRefreshToVerifyTheResult = "native.SubmittedRefreshToVerifyTheResult";
    public const string NativeNNmergeStatusReview = "native.NNmergeStatusReview";
    public const string NativeMarkReadyForReview = "native.MarkReadyForReview";
    public const string NativeAutoMergeEnabled = "native.AutoMergeEnabled";
    public const string NativeDisableAutoMerge = "native.DisableAutoMerge";
    public const string NativeMerge = "native.Merge";
    public const string NativeEnableAutoMerge = "native.EnableAutoMerge";
    public const string NativeUpdateBranch = "native.UpdateBranch";
    public const string NativeViewChecks = "native.ViewChecks";
    public const string NativeReviewers = "native.Reviewers";
    public const string NativeCommits = "native.Commits";
    public const string NativeFileDifferences = "native.FileDifferences";
    public const string NativeDiscussionAndReview = "native.DiscussionAndReview";
    public const string NativeChecks = "native.Checks";
    public const string NativeShowingSomeChecks = "native.ShowingSomeChecks";
    public const string NativeRerunFailedChecks = "native.RerunFailedChecks";
    public const string NativeInvited = "native.Invited";
    public const string NativeInviteAgain = "native.InviteAgain";
    public const string NativeShowingSomeReviewers = "native.ShowingSomeReviewers";
    public const string NativeNoReviewers = "native.NoReviewers";
    public const string NativeFindReviewers = "native.FindReviewers";
    public const string NativeFindCandidates = "native.FindCandidates";
    public const string NativeInvite = "native.Invite";
    public const string NativeNoMatchingCandidates = "native.NoMatchingCandidates";
    public const string NativeCommitsUnavailableOnThisPlatform = "native.CommitsUnavailableOnThisPlatform";
    public const string NativeShowingSomeCommits = "native.ShowingSomeCommits";
    public const string NativeNoCommits = "native.NoCommits";
    public const string NativeFirstCommitInclusive = "native.FirstCommitInclusive";
    public const string NativeLastCommitInclusive = "native.LastCommitInclusive";
    public const string NativeCompareSelectedCommits = "native.CompareSelectedCommits";
    public const string NativeSelectFirstAndLastCommits = "native.SelectFirstAndLastCommits";
    public const string NativeNoFileDifferences = "native.NoFileDifferences";
    public const string NativeNoTextDiffAvailableForThisFile = "native.NoTextDiffAvailableForThisFile";
    public const string NativeReadFullFile = "native.ReadFullFile";
    public const string NativeReadMarkersUnavailableOnThisPlatform = "native.ReadMarkersUnavailableOnThisPlatform";
    public const string NativeNoMarkerAvailable = "native.NoMarkerAvailable";
    public const string NativeContentChanged = "native.ContentChanged";
    public const string NativeGetReadStatus = "native.GetReadStatus";
    public const string NativeAddLineComment = "native.AddLineComment";
    public const string NativeThisAccountCannotReviewTheChange = "native.ThisAccountCannotReviewTheChange";
    public const string NativeFileVersion = "native.FileVersion";
    public const string NativeNewVersion = "native.NewVersion";
    public const string NativeOldVersion = "native.OldVersion";
    public const string NativeStartLine = "native.StartLine";
    public const string NativeEndLineOptionalForOneLine = "native.EndLineOptionalForOneLine";
    public const string NativeLineComment = "native.LineComment";
    public const string NativePostLineComment = "native.PostLineComment";
    public const string NativeAddToPendingReview = "native.AddToPendingReview";
    public const string NativePendingReviewComments = "native.PendingReviewComments";
    public const string NativeDiscardPendingReviewAndComments = "native.DiscardPendingReviewAndComments";
    public const string NativeReviewComments = "native.ReviewComments";
    public const string NativeApprove = "native.Approve";
    public const string NativeRequestChanges = "native.RequestChanges";
    public const string NativeComment = "native.Comment";
    public const string NativeSubmitPendingCommentsAnd = "native.SubmitPendingCommentsAnd";
    public const string NativeShowingSomeDiscussions = "native.ShowingSomeDiscussions";
    public const string NativeNoDiscussions = "native.NoDiscussions";
    public const string NativeResolved = "native.Resolved";
    public const string NativeUnresolved = "native.Unresolved";
    public const string NativeAnonymous = "native.Anonymous";
    public const string NativePending = "native.Pending";
    public const string NativeCommentText = "native.CommentText";
    public const string NativeSaveChanges = "native.SaveChanges";
    public const string NativeDeleteComment = "native.DeleteComment";
    public const string NativeReply = "native.Reply";
    public const string NativePostReply = "native.PostReply";
    public const string NativeAddReplyToPendingReview = "native.AddReplyToPendingReview";
    public const string NativeReopenDiscussion = "native.ReopenDiscussion";
    public const string NativeResolveDiscussion = "native.ResolveDiscussion";
    public const string NativeChangeRequestUrl = "native.ChangeRequestUrl";
    public const string NativeTrackChangeRequest = "native.TrackChangeRequest";
    public const string NativeLinkTheUrlToThisTask = "native.LinkTheUrlToThisTask";
    public const string NativeEnterAValidChangeRequestUrl = "native.EnterAValidChangeRequestUrl";
    public const string NativeRefreshProviderStatus = "native.RefreshProviderStatus";
    public const string NativeViewChangeSummariesForAccessibleTasks = "native.ViewChangeSummariesForAccessibleTasks";
    public const string NativeNoChanges = "native.NoChanges";
    public const string NativeCouldNotReadStatus = "native.CouldNotReadStatus";
    public const string NativeOpenChangeDetails = "native.OpenChangeDetails";
    public const string NativeNoMatchingProvider = "native.NoMatchingProvider";
    public const string NativeLoadingChangeStatus = "native.LoadingChangeStatus";
    public const string NativeStopTracking = "native.StopTracking";
    public const string NativeNoChangeRequestsTrackedForThisTask = "native.NoChangeRequestsTrackedForThisTask";
    public const string NativeVersionOrLinkChangedReopenDetails = "native.VersionOrLinkChangedReopenDetails";
    public const string NativeSyncFailedCheckProviderConnectionAndRefresh = "native.SyncFailedCheckProviderConnectionAndRefresh";
    public const string NativeSyncInterruptedRefreshThePage = "native.SyncInterruptedRefreshThePage";
    public const string NativeSyncingChangeRequests = "native.SyncingChangeRequests";
    public const string NativeChangeScope = "native.ChangeScope";
    public const string NativeUnstaged = "native.Unstaged";
    public const string NativeStaged = "native.Staged";
    public const string NativeAllUncommitted = "native.AllUncommitted";
    public const string NativeCompareBranches = "native.CompareBranches";
    public const string NativeFindBranchToCompare = "native.FindBranchToCompare";
    public const string NativeLeaveBlankToListBranches = "native.LeaveBlankToListBranches";
    public const string NativeViewBranch = "native.ViewBranch";
    public const string NativeComparisonBase = "native.ComparisonBase";
    public const string NativeCurrentWorkspace = "native.CurrentWorkspace";
    public const string NativeAutomatic = "native.Automatic";
    public const string NativeFindABranch = "native.FindABranch";
    public const string NativeFindABase = "native.FindABase";
    public const string NativeBranchesAndCommits = "native.BranchesAndCommits";
    public const string NativeLoadCommits = "native.LoadCommits";
    public const string NativeCommitListTruncated = "native.CommitListTruncated";
    public const string NativeNoCommitsToCompare = "native.NoCommitsToCompare";
    public const string NativeCompareSelectedCommitsText = "native.CompareSelectedCommitsText";
    public const string NativeEndCommitMustBeAtOrAfter = "native.EndCommitMustBeAtOrAfter";
    public const string NativeLoadChanges = "native.LoadChanges";
    public const string NativeBackToWorkspace = "native.BackToWorkspace";
    public const string NativeUndoLastStagingOperation = "native.UndoLastStagingOperation";
    public const string NativeRestoreStagedContentForThesePathsAnd = "native.RestoreStagedContentForThesePathsAnd";
    public const string NativeFiles = "native.Files";
    public const string NativeNbase = "native.Nbase";
    public const string NativeNMoreUntrackedFilesOmitted = "native.NMoreUntrackedFilesOmitted";
    public const string NativeFilterChanges = "native.FilterChanges";
    public const string NativeAllFiles = "native.AllFiles";
    public const string NativeApplyFilter = "native.ApplyFilter";
    public const string NativeFiltering = "native.Filtering";
    public const string NativeMatchingFiles = "native.MatchingFiles";
    public const string NativeFilterFailedReloadChanges = "native.FilterFailedReloadChanges";
    public const string NativeChangedFiles = "native.ChangedFiles";
    public const string NativeThisCannotBeUndoneUntrackedFilesWill = "native.ThisCannotBeUndoneUntrackedFilesWill";
    public const string NativeStageFiles = "native.StageFiles";
    public const string NativeUnstageFiles = "native.UnstageFiles";
    public const string NativeUntracked = "native.Untracked";
    public const string NativeAdded = "native.Added";
    public const string NativeDeleted = "native.Deleted";
    public const string NativeRenamed = "native.Renamed";
    public const string NativeModified = "native.Modified";
    public const string NativeBinaryFile = "native.BinaryFile";
    public const string NativeSubmodule = "native.Submodule";
    public const string NativeLargeFileLimitedDiff = "native.LargeFileLimitedDiff";
    public const string NativeStageFile = "native.StageFile";
    public const string NativeUnstageFile = "native.UnstageFile";
    public const string NativeDeleteUntrackedFile = "native.DeleteUntrackedFile";
    public const string NativeDiscardUnstagedChanges = "native.DiscardUnstagedChanges";
    public const string NativeShowMatchingHunksOnly = "native.ShowMatchingHunksOnly";
    public const string NativeShowFullDiff = "native.ShowFullDiff";
    public const string NativeReadNewFile = "native.ReadNewFile";
    public const string NativeCurrentDirectoryIsOutsideAGitRepository = "native.CurrentDirectoryIsOutsideAGitRepository";
    public const string NativeCheckingRepository = "native.CheckingRepository";
    public const string NativeCheck = "native.Check";
    public const string NativeSignInStatus = "native.SignInStatus";
    public const string NativeSignedIn = "native.SignedIn";
    public const string NativeSignInRequired = "native.SignInRequired";
    public const string NativeServiceUnavailable = "native.ServiceUnavailable";
    public const string NativeManageWorktrees = "native.ManageWorktrees";
    public const string NativeDirectoryOrBranchChangedRefresh = "native.DirectoryOrBranchChangedRefresh";
    public const string NativeNoCheckoutForThisBranchUseBranch = "native.NoCheckoutForThisBranchUseBranch";
    public const string NativeDiffExceedsTheHostLimitNarrowThe = "native.DiffExceedsTheHostLimitNarrowThe";
    public const string NativeNoCommonAncestorChooseAnotherBase = "native.NoCommonAncestorChooseAnotherBase";
    public const string NativeFailedToLoadLocalChangesCheckThe = "native.FailedToLoadLocalChangesCheckThe";
    public const string NativeFileChangedReviewTheDiffAgain = "native.FileChangedReviewTheDiffAgain";
    public const string NativeADirectoryReplacedTheFileCheckThe = "native.ADirectoryReplacedTheFileCheckThe";
    public const string NativeBranchAlreadyExistsChooseAnotherName = "native.BranchAlreadyExistsChooseAnotherName";
    public const string NativeInvalidBranchName = "native.InvalidBranchName";
    public const string NativeTaskBusyTryLater = "native.TaskBusyTryLater";
    public const string NativeOperationUnconfirmedVerifyStatus = "native.OperationUnconfirmedVerifyStatus";
    public const string NativeOutcomeUnknownVerifyStatus = "native.OutcomeUnknownVerifyStatus";
    public const string NativeHostAcceptedTheOperation = "native.HostAcceptedTheOperation";
    public const string NativeRefreshToVerifyTheResult = "native.RefreshToVerifyTheResult";
    public const string NativeRequestedBase = "native.RequestedBase";
    public const string NativeCreating = "native.Creating";
    public const string NativeStopCreation = "native.StopCreation";
    public const string NativeStopCreationAndKeepPendingMessagesQueued = "native.StopCreationAndKeepPendingMessagesQueued";
    public const string NativeRetryCreation = "native.RetryCreation";
    public const string NativeFetchTheBranchAgainCreateTheWorktree = "native.FetchTheBranchAgainCreateTheWorktree";
    public const string NativeUseFetchedBranch = "native.UseFetchedBranch";
    public const string NativeCreateFromExistingReferencesWithoutFetching = "native.CreateFromExistingReferencesWithoutFetching";
    public const string NativeWithdrawRequest = "native.WithdrawRequest";
    public const string NativeWithdrawTheWorktreeRequestAndUseThe = "native.WithdrawTheWorktreeRequestAndUseThe";
    public const string NativeWorktreesRequireAGitRepository = "native.WorktreesRequireAGitRepository";
    public const string NativeWorkspaceIsReadOnly = "native.WorkspaceIsReadOnly";
    public const string NativeRepositoryOutsideWritableRoots = "native.RepositoryOutsideWritableRoots";
    public const string NativeCannotRequestAnotherWorktreeForThisTask = "native.CannotRequestAnotherWorktreeForThisTask";
    public const string NativeRestoring = "native.Restoring";
    public const string NativeMissingWorktreeDirectory = "native.MissingWorktreeDirectory";
    public const string NativeOriginalBranchDeletedRecreateItFromThe = "native.OriginalBranchDeletedRecreateItFromThe";
    public const string NativeUseExistingBranch = "native.UseExistingBranch";
    public const string NativeUnknownBranchStatus = "native.UnknownBranchStatus";
    public const string NativeRestoreWorktree = "native.RestoreWorktree";
    public const string NativeCheckOutToAndResumeQueuedMessages = "native.CheckOutToAndResumeQueuedMessages";
    public const string NativeContinueInOriginalProject = "native.ContinueInOriginalProject";
    public const string NativeTheTaskWillLeaveThisWorktreeAnd = "native.TheTaskWillLeaveThisWorktreeAnd";
    public const string NativeCheckArchiveCleanup = "native.CheckArchiveCleanup";
    public const string NativeWaitingForCleanup = "native.WaitingForCleanup";
    public const string NativeNoCleanupRecords = "native.NoCleanupRecords";
    public const string NativeWorktreeRemoved = "native.WorktreeRemoved";
    public const string NativeWorktreeRetained = "native.WorktreeRetained";
    public const string NativeCleanupFailedCheckTheDirectory = "native.CleanupFailedCheckTheDirectory";
    public const string NativeAwaitingCleanup = "native.AwaitingCleanup";
    public const string NativeNewBranchName = "native.NewBranchName";
    public const string NativeLeaveBlankForAutomaticNaming = "native.LeaveBlankForAutomaticNaming";
    public const string NativeFindStartingBranch = "native.FindStartingBranch";
    public const string NativeStartingBranch = "native.StartingBranch";
    public const string NativeCurrentHead = "native.CurrentHead";
    public const string NativeFindBranch = "native.FindBranch";
    public const string NativeNoMatchingBranches = "native.NoMatchingBranches";
    public const string NativeEditWorktreeRequest = "native.EditWorktreeRequest";
    public const string NativeRequestWorktree = "native.RequestWorktree";
    public const string NativeConfirmWorktreeRequest = "native.ConfirmWorktreeRequest";
    public const string NativeBaseNnewBranchNcreateAndEnterThe = "native.BaseNnewBranchNcreateAndEnterThe";
    public const string NativeConfirmText = "native.ConfirmText";
    public const string NativeCommitHistoryUnavailable = "native.CommitHistoryUnavailable";
    public const string NativePartialCommitList = "native.PartialCommitList";
    public const string NativeNoCommitsToView = "native.NoCommitsToView";
    public const string NativeStartCommit = "native.StartCommit";
    public const string NativeEndCommit = "native.EndCommit";
    public const string NativeViewSelectedRange = "native.ViewSelectedRange";
    public const string NativeEndCommitMustBeAtOrAfterText = "native.EndCommitMustBeAtOrAfterText";
    public const string NativeViewDiff = "native.ViewDiff";
    public const string NativeCannotLoadReadStatusReopenTheDiff = "native.CannotLoadReadStatusReopenTheDiff";
    public const string NativePartialReadMarkers = "native.PartialReadMarkers";
    public const string NativeChangedFilesText = "native.ChangedFilesText";
    public const string NativeMarkUnread = "native.MarkUnread";
    public const string NativeMarkViewed = "native.MarkViewed";
    public const string NativeTextDiffUnavailableForBinaryFilesLarge = "native.TextDiffUnavailableForBinaryFilesLarge";
    public const string NativeReadThisVersion = "native.ReadThisVersion";
    public const string NativeSelectLine = "native.SelectLine";
    public const string NativePostLineCommentNow = "native.PostLineCommentNow";
    public const string NativeAddToPendingReviewText = "native.AddToPendingReviewText";
    public const string NativeNpendingReviewComments = "native.NpendingReviewComments";
    public const string NativeReviewCommentsText = "native.ReviewCommentsText";
    public const string NativeSubmitComment = "native.SubmitComment";
    public const string NativeApproveChanges = "native.ApproveChanges";
    public const string NativeRequestChangesText = "native.RequestChangesText";
    public const string NativeDiscardPendingReview = "native.DiscardPendingReview";
    public const string NativePartialDiscussionList = "native.PartialDiscussionList";
    public const string NativeOutdated = "native.Outdated";
    public const string NativeDiscussionStatus = "native.DiscussionStatus";
    public const string NativeCommentAuthorAndTime = "native.CommentAuthorAndTime";
    public const string NativeEditComment = "native.EditComment";
    public const string NativeSaveComment = "native.SaveComment";
    public const string NativeEditCommentText = "native.EditCommentText";
    public const string NativeReplyToDiscussion = "native.ReplyToDiscussion";
    public const string NativeAddPendingReply = "native.AddPendingReply";
    public const string NativeLinkNextMessageToThisChange = "native.LinkNextMessageToThisChange";
    public const string NativeNtaskNreplaceTheStagedChangeForThis = "native.NtaskNreplaceTheStagedChangeForThis";
    public const string NativeClearStagedChange = "native.ClearStagedChange";
    public const string NativeTaskNclearAnyStagedChangeReference = "native.TaskNclearAnyStagedChangeReference";
    public const string NativeMarkReadyForReviewText = "native.MarkReadyForReviewText";
    public const string NativeUpdateBranchText = "native.UpdateBranchText";
    public const string NativeAutoMergeEnabledText = "native.AutoMergeEnabledText";
    public const string NativeMergeNow = "native.MergeNow";
    public const string NativeEnableAutoMergeText = "native.EnableAutoMergeText";
    public const string NativeBranchAndTaskActions = "native.BranchAndTaskActions";
    public const string NativeReviewerStatus = "native.ReviewerStatus";
    public const string NativePartialReviewerList = "native.PartialReviewerList";
    public const string NativeFindReviewerByLoginOrName = "native.FindReviewerByLoginOrName";
    public const string NativeFindReviewer = "native.FindReviewer";
    public const string NativeNoCandidates = "native.NoCandidates";
    public const string NativeRequestReview = "native.RequestReview";
    public const string NativeLinkedIssuesN = "native.LinkedIssuesN";
    public const string NativeDescription = "native.Description";
    public const string NativeCouldNotLoadDescriptionReopenDescriptionAnd = "native.CouldNotLoadDescriptionReopenDescriptionAnd";
    public const string NativeCouldNotLoadActivityReopenDescriptionAnd = "native.CouldNotLoadActivityReopenDescriptionAnd";
    public const string NativeActivityUnavailable = "native.ActivityUnavailable";
    public const string NativePostComment = "native.PostComment";
    public const string NativePartialActivityList = "native.PartialActivityList";
    public const string NativeChecksText = "native.ChecksText";
    public const string NativeBackToReviews = "native.BackToReviews";
    public const string NativeOpenReview = "native.OpenReview";
    public const string NativeEnterAChangeRequestUrl = "native.EnterAChangeRequestUrl";
    public const string NativeRepositoryHostOwnerRepositoryBlankForAll = "native.RepositoryHostOwnerRepositoryBlankForAll";
    public const string NativeSearchLoadedTitlesAuthorsOrUrls = "native.SearchLoadedTitlesAuthorsOrUrls";
    public const string NativeReviewScope = "native.ReviewScope";
    public const string NativeRequestedFromMe = "native.RequestedFromMe";
    public const string NativeCreatedByMe = "native.CreatedByMe";
    public const string NativeInvolvingMe = "native.InvolvingMe";
    public const string NativeAwaitingMyReviewAcrossRepositories = "native.AwaitingMyReviewAcrossRepositories";
    public const string NativeNoProviderAvailableCheckRepositoryAndExtension = "native.NoProviderAvailableCheckRepositoryAndExtension";
    public const string NativeFilterUnsupportedByThisHost = "native.FilterUnsupportedByThisHost";
    public const string NativeLoadFailedResultsMayBeStale = "native.LoadFailedResultsMayBeStale";
    public const string NativeMatchesLoaded = "native.MatchesLoaded";
    public const string NativeDraft = "native.Draft";
    public const string NativeView = "native.View";
    public const string NativeRefreshRepositories = "native.RefreshRepositories";
    public const string NativeNewCommitsRefreshTheChangeRequestTo = "native.NewCommitsRefreshTheChangeRequestTo";
    public const string NativeReviewConnectionClosedRefreshTheRequest = "native.ReviewConnectionClosedRefreshTheRequest";
    public const string NativeReviewDisconnectedRefreshTheRequest = "native.ReviewDisconnectedRefreshTheRequest";
    public const string NativeRefreshChangeRequest = "native.RefreshChangeRequest";
    public const string NativeCouldNotLoadChangeRequestCheckAccess = "native.CouldNotLoadChangeRequestCheckAccess";
    public const string NativeN = "native.N";
    public const string NativeReviewChecksMergeUnresolved = "native.ReviewChecksMergeUnresolved";
    public const string NativeDescriptionAndActivity = "native.DescriptionAndActivity";
    public const string NativeDiscussAndSubmitReview = "native.DiscussAndSubmitReview";
    public const string NativeCheckResults = "native.CheckResults";
    public const string NativeCommitHistory = "native.CommitHistory";
    public const string NativeEnterContentFirst = "native.EnterContentFirst";
    public const string NativeCommitsChangedRefreshAndReviewAgain = "native.CommitsChangedRefreshAndReviewAgain";
    public const string NativeProviderRefusedTheActionCheckPermissionsAnd = "native.ProviderRefusedTheActionCheckPermissionsAnd";
    public const string NativeOutcomeUnknownRefreshAndVerifyBeforeRetrying = "native.OutcomeUnknownRefreshAndVerifyBeforeRetrying";
    public const string NativeServiceAcceptedTheOperation = "native.ServiceAcceptedTheOperation";
    public const string NativeServiceAcceptedTheOperationRefreshToVerify = "native.ServiceAcceptedTheOperationRefreshToVerify";
    public const string NativeExtensionActivationUnconfirmedRefreshToCheck = "native.ExtensionActivationUnconfirmedRefreshToCheck";
    public const string NativeUpdatesInterruptedRefreshToRetry = "native.UpdatesInterruptedRefreshToRetry";
    public const string NativeConnecting = "native.Connecting";
    public const string NativeRunning = "native.Running";
    public const string NativeCompleted = "native.Completed";
    public const string NativeFailed = "native.Failed";
    public const string NativeEnded = "native.Ended";
    public const string NativeEarlierOutputExpired = "native.EarlierOutputExpired";
    public const string NativeShowingRecentOutputOnlyN = "native.ShowingRecentOutputOnlyN";
    public const string NativeLocalChanges = "native.LocalChanges";
    public const string NativeChangeRequests = "native.ChangeRequests";
    public const string NativeCodeReview = "native.CodeReview";
    public const string NativeFilesAndReferences = "native.FilesAndReferences";
    public const string NativeOfficePreview = "native.OfficePreview";
    public const string NativeVoiceAndNarration = "native.VoiceAndNarration";
    public const string NativeMessageFeedbackText = "native.MessageFeedbackText";
    public const string NativeRelatedTaskUsage = "native.RelatedTaskUsage";
    public const string NativeAvailableSkills = "native.AvailableSkills";
    public const string NativeUpcoming = "native.Upcoming";
    public const string NativeExtensionRuntime = "native.ExtensionRuntime";
    public const string NativeInteractiveComponents = "native.InteractiveComponents";
    public const string NativeSearchAndWebAccess = "native.SearchAndWebAccess";
    public const string NativeViewLocalChangesAndManageRequestsAnd = "native.ViewLocalChangesAndManageRequestsAnd";
    public const string NativeChatImport = "native.ChatImport";
    public const string NativeCreateTasksFromADeepseekZipExport = "native.CreateTasksFromADeepseekZipExport";
    public const string NativeSearchTaskSkills = "native.SearchTaskSkills";
    public const string NativeInsertIntoDraft = "native.InsertIntoDraft";
    public const string NativeNoMatchingSkills = "native.NoMatchingSkills";
    public const string NativeWebSearch = "native.WebSearch";
    public const string NativeReadWebPages = "native.ReadWebPages";
    public const string NativeSavedServiceUnavailable = "native.SavedServiceUnavailable";
    public const string NativeSave = "native.Save";
    public const string NativeSettings = "native.Settings";
    public const string NativeSelectAnAvailableService = "native.SelectAnAvailableService";
    public const string NativeComponents = "native.Components";
    public const string NativeNoInteractiveComponentsAvailable = "native.NoInteractiveComponentsAvailable";
    public const string NativeTasksLoadedTurns = "native.TasksLoadedTurns";
    public const string NativeMainTask = "native.MainTask";
    public const string NativeSubtask = "native.Subtask";
    public const string NativeTurnsStepsNTokens = "native.TurnsStepsNTokens";
    public const string NativeNoScheduledTasksRunning = "native.NoScheduledTasksRunning";
    public const string NativeConnectingSharedChannel = "native.ConnectingSharedChannel";
    public const string NativeRequestingDocumentLease = "native.RequestingDocumentLease";
    public const string NativeSelection = "native.Selection";
    public const string NativeZoomPercentage = "native.ZoomPercentage";
    public const string NativeSheet = "native.Sheet";
    public const string NativeSlide = "native.Slide";
    public const string NativeDisplayUpdateFailedReopenTheDocument = "native.DisplayUpdateFailedReopenTheDocument";
    public const string NativeShowingSharedFrames = "native.ShowingSharedFrames";
    public const string NativeShowingStaticPreview = "native.ShowingStaticPreview";
    public const string NativePositionTwipsAreaTwips = "native.PositionTwipsAreaTwips";
    public const string NativePlaybackInterruptedShowingStaticPreview = "native.PlaybackInterruptedShowingStaticPreview";
    public const string NativeWaitingForSlides = "native.WaitingForSlides";
    public const string NativeNoSlidesReceivedShowingStaticPreviewReconnect = "native.NoSlidesReceivedShowingStaticPreviewReconnect";
    public const string NativePresentationEnded = "native.PresentationEnded";
    public const string NativePresentingSlide = "native.PresentingSlide";
    public const string NativePausedOnSlide = "native.PausedOnSlide";
    public const string NativeReconnecting = "native.Reconnecting";
    public const string NativeChannelUnavailableTryLater = "native.ChannelUnavailableTryLater";
    public const string NativeDocumentConnected = "native.DocumentConnected";
    public const string NativeDocumentEngineStoppedReopenTheDocument = "native.DocumentEngineStoppedReopenTheDocument";
    public const string NativeSharedFramesUnavailableShowingStaticPreviewReconnect = "native.SharedFramesUnavailableShowingStaticPreviewReconnect";
    public const string NativeReconnectChannel = "native.ReconnectChannel";
    public const string NativeRequestSharedFrame = "native.RequestSharedFrame";
    public const string NativeStartPresentation = "native.StartPresentation";
    public const string NativePreviousSlide = "native.PreviousSlide";
    public const string NativeNextSlide = "native.NextSlide";
    public const string NativePause = "native.Pause";
    public const string NativeResume = "native.Resume";
    public const string NativeStop = "native.Stop";
    public const string NativeResizePresentation = "native.ResizePresentation";
    public const string NativeStartStreaming = "native.StartStreaming";
    public const string NativeStopStreaming = "native.StopStreaming";
    public const string NativeSwitch = "native.Switch";
    public const string NativeApplyZoom = "native.ApplyZoom";
    public const string NativeMoveUp = "native.MoveUp";
    public const string NativeMoveDown = "native.MoveDown";
    public const string NativeMoveLeft = "native.MoveLeft";
    public const string NativeMoveRight = "native.MoveRight";
    public const string NativeStartOfDocument = "native.StartOfDocument";
    public const string NativeEndOfDocument = "native.EndOfDocument";
    public const string NativeSelectAll = "native.SelectAll";
    public const string NativeNext = "native.Next";
    public const string NativeCellOrRange = "native.CellOrRange";
    public const string NativeSelectRange = "native.SelectRange";
    public const string NativeViewRowAndColumnHeaders = "native.ViewRowAndColumnHeaders";
    public const string NativeReadText = "native.ReadText";
    public const string NativeReadHtml = "native.ReadHtml";
    public const string NativeCopySelection = "native.CopySelection";
    public const string NativeCopyTheSelectedPlainTextToThe = "native.CopyTheSelectedPlainTextToThe";
    public const string NativeSelectionCopied = "native.SelectionCopied";
    public const string NativeOpenAWorkspaceSessionToPreviewOffice = "native.OpenAWorkspaceSessionToPreviewOffice";
    public const string NativeWorkspaceFilePath = "native.WorkspaceFilePath";
    public const string NativeExampleReportsBudgetXlsx = "native.ExampleReportsBudgetXlsx";
    public const string NativeCheckingPreviewService = "native.CheckingPreviewService";
    public const string NativeReleaseUnconfirmedLeaseInterrupted = "native.ReleaseUnconfirmedLeaseInterrupted";
    public const string NativeInteractivePreviewSupportsDocxXlsxAndPptx = "native.InteractivePreviewSupportsDocxXlsxAndPptx";
    public const string NativeEnterAWordExcelOrPowerpointPath = "native.EnterAWordExcelOrPowerpointPath";
    public const string NativeOpening = "native.Opening";
    public const string NativeLoadingFonts = "native.LoadingFonts";
    public const string NativeStartingDocumentEngine = "native.StartingDocumentEngine";
    public const string NativeReadingDocument = "native.ReadingDocument";
    public const string NativeInteractivePreviewFailedRetryOrOpenPdf = "native.InteractivePreviewFailedRetryOrOpenPdf";
    public const string NativeConversionFailedCheckTheFilePermissionsAnd = "native.ConversionFailedCheckTheFilePermissionsAnd";
    public const string NativeInteractivePreview = "native.InteractivePreview";
    public const string NativePdfPreview = "native.PdfPreview";
    public const string NativeClosePreview = "native.ClosePreview";
    public const string NativeClosed = "native.Closed";
    public const string NativeInteractivePreviewUnavailableOnThisHostTry = "native.InteractivePreviewUnavailableOnThisHostTry";
    public const string NativeInteractivePreviewDisabled = "native.InteractivePreviewDisabled";
    public const string NativeViewDocumentsSpreadsheetsAndPresentationsInThe = "native.ViewDocumentsSpreadsheetsAndPresentationsInThe";
    public const string NativeCannotConnectToInteractivePreviewTryPdf = "native.CannotConnectToInteractivePreviewTryPdf";
    public const string NativePage = "native.Page";
    public const string NativeMissingFonts = "native.MissingFonts";
    public const string NativePreviousPage = "native.PreviousPage";
    public const string NativeNextPage = "native.NextPage";
    public const string NativeAnswerAddedToTask = "native.AnswerAddedToTask";
    public const string NativeQuestionClosedCheckRecentMessages = "native.QuestionClosedCheckRecentMessages";
    public const string NativeInitializeDefaultModel = "native.InitializeDefaultModel";
    public const string NativeKeepTheAccountDefaultIfValidOtherwise = "native.KeepTheAccountDefaultIfValidOtherwise";
    public const string NativeNoDefaultModelAvailable = "native.NoDefaultModelAvailable";
    public const string NativeDefaultModelIs = "native.DefaultModelIs";
    public const string NativeViewEarlierRecords = "native.ViewEarlierRecords";
    public const string NativeRefreshForNewRecords = "native.RefreshForNewRecords";
    public const string NativeYou = "native.You";
    public const string NativeAssistant = "native.Assistant";
    public const string NativeSystem = "native.System";
    public const string NativeNoConversationsHere = "native.NoConversationsHere";
    public const string NativeBlockPluginAccess = "native.BlockPluginAccess";
    public const string NativeAllowSelectedActionsOnly = "native.AllowSelectedActionsOnly";
    public const string NativeAllowAllPluginsAndFutureActions = "native.AllowAllPluginsAndFutureActions";
    public const string NativeNoPluginsToAuthorize = "native.NoPluginsToAuthorize";
    public const string NativeChangesAffectAllVisitorsToThisLink = "native.ChangesAffectAllVisitorsToThisLink";
    public const string NativeSaveGuestAccess = "native.SaveGuestAccess";
    public const string NativeSharingPermissionsChangedRefreshAndSelectAgain = "native.SharingPermissionsChangedRefreshAndSelectAgain";
    public const string NativeGuestAccessSaved = "native.GuestAccessSaved";
    public const string NativeVerifyGuestAccess = "native.VerifyGuestAccess";
    public const string NativeRecording = "native.Recording";
    public const string NativeUpToFSecondsConfirmToSend = "native.UpToFSecondsConfirmToSend";
    public const string NativeStopAndTranscribe = "native.StopAndTranscribe";
    public const string NativeDiscardRecording = "native.DiscardRecording";
    public const string NativeRecordingEnded = "native.RecordingEnded";
    public const string NativeIncompleteRecordingTryAgain = "native.IncompleteRecordingTryAgain";
    public const string NativePreparingAudio = "native.PreparingAudio";
    public const string NativeReadAloud = "native.ReadAloud";
    public const string NativePlaybackFailedCheckAudioOutput = "native.PlaybackFailedCheckAudioOutput";
    public const string NativeNoNarrationServiceAvailable = "native.NoNarrationServiceAvailable";
    public const string NativeVoice = "native.Voice";
    public const string NativePreviewLanguage = "native.PreviewLanguage";
    public const string NativeChinese = "native.Chinese";
    public const string NativeJapanese = "native.Japanese";
    public const string NativeSaveVoice = "native.SaveVoice";
    public const string NativeUseThisVoiceForFutureNarration = "native.UseThisVoiceForFutureNarration";
    public const string NativeVoiceSavedAndVerified = "native.VoiceSavedAndVerified";
    public const string NativeNarrationSignIn = "native.NarrationSignIn";
    public const string NativePreview = "native.Preview";
    public const string NativeSynthesizingTheExampleMayIncurChargesContinue = "native.SynthesizingTheExampleMayIncurChargesContinue";
    public const string NativePlayingPreview = "native.PlayingPreview";
    public const string NativeAssistantRepliesInTheLastMessages = "native.AssistantRepliesInTheLastMessages";
    public const string NativeReadSelectedReply = "native.ReadSelectedReply";
    public const string NativeReadingThisReplyWithTheSavedVoice = "native.ReadingThisReplyWithTheSavedVoice";
    public const string NativeNoReadableTextInThisReply = "native.NoReadableTextInThisReply";
    public const string NativeSynthesizingPart = "native.SynthesizingPart";
    public const string NativePlayingPart = "native.PlayingPart";
    public const string NativeCurrentVoice = "native.CurrentVoice";
    public const string NativeSignInOrConfigureAnApiKey = "native.SignInOrConfigureAnApiKey";
    public const string NativeNarrationUnavailableRefresh = "native.NarrationUnavailableRefresh";
    public const string NativeOpenATaskToReadRepliesAloud = "native.OpenATaskToReadRepliesAloud";
    public const string NativeNoRecentRepliesToReadAloud = "native.NoRecentRepliesToReadAloud";
    public const string NativeVoiceInput = "native.VoiceInput";
    public const string NativeTranscribeAudioIntoAnEditableDraft = "native.TranscribeAudioIntoAnEditableDraft";
    public const string NativeCheckTheVoiceExtensionAndRefresh = "native.CheckTheVoiceExtensionAndRefresh";
    public const string NativeReadRepliesAloud = "native.ReadRepliesAloud";
    public const string NativeChooseAVoiceAndPlayTaskReplies = "native.ChooseAVoiceAndPlayTaskReplies";
    public const string NativeCouldNotLoadNarrationOrRepliesRefresh = "native.CouldNotLoadNarrationOrRepliesRefresh";
    public const string NativeAllowDesktopMicrophoneAccessInWindowsPrivacy = "native.AllowDesktopMicrophoneAccessInWindowsPrivacy";
    public const string NativeReplyOrVoiceChangedRefreshAndSelect = "native.ReplyOrVoiceChangedRefreshAndSelect";
    public const string NativeSynthesisFailedCheckSignInAndAccount = "native.SynthesisFailedCheckSignInAndAccount";
    public const string NativeNarrationRetry = "native.NarrationRetry";
    public const string NativeNarrationQuota = "native.NarrationQuota";
    public const string NativeNarrationText = "native.NarrationText";
    public const string NativeTranscriptionFailedCheckServiceAndSignIn = "native.TranscriptionFailedCheckServiceAndSignIn";
    public const string NativeInvalidRecordingFormatOrDurationRecordAgain = "native.InvalidRecordingFormatOrDurationRecordAgain";
    public const string NativeUnconfirmedVoiceOperationRefreshToCheck = "native.UnconfirmedVoiceOperationRefreshToCheck";
    public const string NativeVoiceOperationIncompleteCheckAudioDevicesAnd = "native.VoiceOperationIncompleteCheckAudioDevicesAnd";
    public const string NativeNoTranscriptionServiceAvailable = "native.NoTranscriptionServiceAvailable";
    public const string NativeTranscriptionService = "native.TranscriptionService";
    public const string NativeCloud = "native.Cloud";
    public const string NativeLocal = "native.Local";
    public const string NativeRecognitionLanguage = "native.RecognitionLanguage";
    public const string NativeDownloadSource = "native.DownloadSource";
    public const string NativeTranscript = "native.Transcript";
    public const string NativeSaveTranscriptionSettings = "native.SaveTranscriptionSettings";
    public const string NativeSaveTheSelectedServiceAndLanguageTo = "native.SaveTheSelectedServiceAndLanguageTo";
    public const string NativeTranscriptionSettingsSavedAndVerified = "native.TranscriptionSettingsSavedAndVerified";
    public const string NativePrepareTranscription = "native.PrepareTranscription";
    public const string NativeLocalTranscriptionMayDownloadAModelAnd = "native.LocalTranscriptionMayDownloadAModelAnd";
    public const string NativeCancelSetup = "native.CancelSetup";
    public const string NativeStopPreparingThisService = "native.StopPreparingThisService";
    public const string NativeStartRecording = "native.StartRecording";
    public const string NativeAppendToTaskDraft = "native.AppendToTaskDraft";
    public const string NativeAppendTheTranscriptToYourExistingDraft = "native.AppendTheTranscriptToYourExistingDraft";
    public const string NativeAddedToDraftReturnToTheWorkspaceText = "native.AddedToDraftReturnToTheWorkspaceText";
    public const string NativeTaskChangedOrSendingCopyTheTranscript = "native.TaskChangedOrSendingCopyTheTranscript";
    public const string NativeServiceUnavailableSelectAnother = "native.ServiceUnavailableSelectAnother";
    public const string NativeCloudText = "native.CloudText";
    public const string NativeLocalText = "native.LocalText";
    public const string NativeReady = "native.Ready";
    public const string NativeWakeWhenRecording = "native.WakeWhenRecording";
    public const string NativeWakingUp = "native.WakingUp";
    public const string NativeSetupRequired = "native.SetupRequired";
    public const string NativeChecking = "native.Checking";
    public const string NativeLoadingText = "native.LoadingText";
    public const string NativeDownloadingFMb = "native.DownloadingFMb";
    public const string NativeCanceling = "native.Canceling";
    public const string NativeCanceled = "native.Canceled";
    public const string NativeSetupFailedCheckNetworkAndDiskSpace = "native.SetupFailedCheckNetworkAndDiskSpace";
    public const string NativeServiceUnavailableText = "native.ServiceUnavailableText";
    public const string NativeResetThisGroup = "native.ResetThisGroup";
    public const string NativeClearAllCustomSettingsIn = "native.ClearAllCustomSettingsIn";
    public const string NativeResetDefaults = "native.ResetDefaults";
    public const string NativeEditByGroup = "native.EditByGroup";
    public const string NativeOpenSettingsFileInLocalEditor = "native.OpenSettingsFileInLocalEditor";
    public const string NativeUsingDefaults = "native.UsingDefaults";
    public const string NativeUnauthorizedClientName = "native.UnauthorizedClientName";
    public const string NativeClientExecutionLimitExceeded = "native.ClientExecutionLimitExceeded";
    public const string NativeClientTextTooLong = "native.ClientTextTooLong";
    public const string NativeOnlyTheSlotsServiceIsAvailable = "native.OnlyTheSlotsServiceIsAvailable";
    public const string NativeMissingClientApplyFunction = "native.MissingClientApplyFunction";
    public const string NativeUnauthorizedClientMember = "native.UnauthorizedClientMember";
    public const string NativeSlotNameOrCountExceedsLimit = "native.SlotNameOrCountExceedsLimit";
    public const string NativeSlotNameMismatch = "native.SlotNameMismatch";
    public const string NativeHostCallLimitExceeded = "native.HostCallLimitExceeded";
    public const string NativeHostArgumentsTooLarge = "native.HostArgumentsTooLarge";
    public const string NativeUnauthorizedClientCapability = "native.UnauthorizedClientCapability";
    public const string NativeHostAcceptsJsonArgumentsOnly = "native.HostAcceptsJsonArgumentsOnly";
    public const string NativeUnsupportedClientSyntaxOrCapability = "native.UnsupportedClientSyntaxOrCapability";
    public const string NativeClientSourceTooLarge = "native.ClientSourceTooLarge";
    public const string NativeHostCallCanceled = "native.HostCallCanceled";
    public const string NativeHostResultUnconfirmedRefreshStatus = "native.HostResultUnconfirmedRefreshStatus";
    public const string NativeHostCallFailedCheckRunAndMethod = "native.HostCallFailedCheckRunAndMethod";
    public const string NativeClientOperationFailedLocalControlsRemoved = "native.ClientOperationFailedLocalControlsRemoved";
    public const string NativeUnauthorizedOperationBlockedLocalControlsRemoved = "native.UnauthorizedOperationBlockedLocalControlsRemoved";
    public const string NativeUnsupportedNativeSlot = "native.UnsupportedNativeSlot";
    public const string NativeSlotRenderingFailedLocalControlsRemoved = "native.SlotRenderingFailedLocalControlsRemoved";
    public const string NativeLocalControlsRemovedRefreshToVerifyThe = "native.LocalControlsRemovedRefreshToVerifyThe";
    public const string NativeTooManyNativeControlsOrNestingLevels = "native.TooManyNativeControlsOrNestingLevels";
    public const string NativeExtensionChangedOrAlreadyRunningLocallyVerify = "native.ExtensionChangedOrAlreadyRunningLocallyVerify";
    public const string NativeHostStartupFailed = "native.HostStartupFailed";
    public const string NativeHostStartupFailedCheckRunStatus = "native.HostStartupFailedCheckRunStatus";
    public const string NativeRunIdChangedRefreshStatus = "native.RunIdChangedRefreshStatus";
    public const string NativeCannotLoadClientSource = "native.CannotLoadClientSource";
    public const string NativeRequestExpired = "native.RequestExpired";
    public const string NativeActivationMismatchRefreshToCheck = "native.ActivationMismatchRefreshToCheck";
    public const string NativeVersionLoadedLocally = "native.VersionLoadedLocally";
    public const string NativeRunWithdrawn = "native.RunWithdrawn";
    public const string NativeExtensionChangedVerifyAndRetry = "native.ExtensionChangedVerifyAndRetry";
    public const string NativeVersionOrRequestUnavailable = "native.VersionOrRequestUnavailable";
    public const string NativeRequestExpiredText = "native.RequestExpiredText";
    public const string NativeHostOperationIncompleteCheckTheRunStatus = "native.HostOperationIncompleteCheckTheRunStatus";
    public const string NativeStatusVerified = "native.StatusVerified";
    public const string NativeStateMismatchCheckTheCurrentVersion = "native.StateMismatchCheckTheCurrentVersion";
    public const string NativeLocalInspectionCapabilitiesUnpublished = "native.LocalInspectionCapabilitiesUnpublished";
    public const string NativeLocalManifestSentWaitingForAQuery = "native.LocalManifestSentWaitingForAQuery";
    public const string NativeEmptyManifestSent = "native.EmptyManifestSent";
    public const string NativeLastLocalQueryReceived = "native.LastLocalQueryReceived";
    public const string NativeLastQueryExpiredOrUndelivered = "native.LastQueryExpiredOrUndelivered";
    public const string NativeLocalInspectionReplyFailedCheckConnection = "native.LocalInspectionReplyFailedCheckConnection";
    public const string NativeReasoningMessage = "native.ReasoningMessage";
    public const string NativeFeedbackMismatchRefreshToVerify = "native.FeedbackMismatchRefreshToVerify";
    public const string NativeWithdrawalUnconfirmedRefreshToCheck = "native.WithdrawalUnconfirmedRefreshToCheck";
    public const string NativeTaskFeedbackUnconfirmedRefreshToCheck = "native.TaskFeedbackUnconfirmedRefreshToCheck";
    public const string NativeFeedbackReceivedRefreshToVerifyBeforeResubmitting = "native.FeedbackReceivedRefreshToVerifyBeforeResubmitting";
    public const string NativeFeedbackChangedElsewhereReopenItToCheck = "native.FeedbackChangedElsewhereReopenItToCheck";
    public const string NativeTaskUnavailableReopenIt = "native.TaskUnavailableReopenIt";
    public const string NativeAssistantMessageMissingRefreshHistory = "native.AssistantMessageMissingRefreshHistory";
    public const string NativeShortenTheDescriptionToBytes = "native.ShortenTheDescriptionToBytes";
    public const string NativeEnterADescriptionOrRemoveWhitespace = "native.EnterADescriptionOrRemoveWhitespace";
    public const string NativeFeedbackRejectedRefreshToCheck = "native.FeedbackRejectedRefreshToCheck";
    public const string NativeEnterASingleFolderNameText = "native.EnterASingleFolderNameText";
    public const string NativeCreatedFolderMismatch = "native.CreatedFolderMismatch";
    public const string NativeUploadReceiptMismatch = "native.UploadReceiptMismatch";
    public const string NativeMessageReceiptUnconfirmed = "native.MessageReceiptUnconfirmed";
    public const string NativeFilterResultsInterrupted = "native.FilterResultsInterrupted";
    public const string NativeEnterHostOwnerRepositorySuchAsGithub = "native.EnterHostOwnerRepositorySuchAsGithub";
    public const string NativeUsingPagePreviewForOffice = "native.UsingPagePreviewForOffice";
    public const string NativePreviewExceedsSizeLimit = "native.PreviewExceedsSizeLimit";
    public const string NativeDocumentEngineExpiredReopenTheDocument = "native.DocumentEngineExpiredReopenTheDocument";
    public const string NativeRowColumn = "native.RowColumn";
    public const string NativeSharedFramesUnavailableReconnectLater = "native.SharedFramesUnavailableReconnectLater";
    public const string NativeStopStreamingFirst = "native.StopStreamingFirst";
    public const string NativeSharedChannelDisconnectedReconnect = "native.SharedChannelDisconnectedReconnect";
    public const string NativeSharedChannelClosed = "native.SharedChannelClosed";
    public const string NativeSharedViewportPendingRetry = "native.SharedViewportPendingRetry";
    public const string NativeSharedFrameTimedOut = "native.SharedFrameTimedOut";
    public const string NativeSharedFrameSizeMismatch = "native.SharedFrameSizeMismatch";
    public const string NativeDocumentReceiverAlreadyAttached = "native.DocumentReceiverAlreadyAttached";
    public const string NativeCannotReadSharedDocumentHandle = "native.CannotReadSharedDocumentHandle";
    public const string NativeOfficeChannelDisconnected = "native.OfficeChannelDisconnected";
    public const string NativeOfficeTextureReadFailed = "native.OfficeTextureReadFailed";
    public const string NativeInvalidSharedHandle = "native.InvalidSharedHandle";
    public const string NativeFrameAcknowledgementTimedOut = "native.FrameAcknowledgementTimedOut";
    public const string NativeDDSharedTexturesRequireWindows = "native.DDSharedTexturesRequireWindows";
    public const string NativeNoAvailableDDHardwareAdapterX = "native.NoAvailableDDHardwareAdapterX";
    public const string NativeInvalidTextureHandle = "native.InvalidTextureHandle";
    public const string NativeDDDimensionsFormatOrFlagsDiffer = "native.DDDimensionsFormatOrFlagsDiffer";
    public const string NativeDDTextureMutexTimedOut = "native.DDTextureMutexTimedOut";
    public const string NativeAcquiresyncFailedXX = "native.AcquiresyncFailedXX";
    public const string NativeInvalidDDMappedRowLength = "native.InvalidDDMappedRowLength";
    public const string NativeFailedXX = "native.FailedXX";
    public const string NativeMissingSpeechServiceData = "native.MissingSpeechServiceData";
    public const string NativeVoiceSettingsMismatchRefresh = "native.VoiceSettingsMismatchRefresh";
    public const string NativeNoSpeechRecognizedRecordAgain = "native.NoSpeechRecognizedRecordAgain";
    public const string NativeVoiceMismatchRefresh = "native.VoiceMismatchRefresh";
    public const string NativeIncompleteAudioFrame = "native.IncompleteAudioFrame";
    public const string NativeInvalidRecordingLimit = "native.InvalidRecordingLimit";
    public const string NativeIncompleteRecording = "native.IncompleteRecording";
    public const string NativeIncompleteAudioSamples = "native.IncompleteAudioSamples";
    public const string NativeRecordingTooLongTryAShorterClip = "native.RecordingTooLongTryAShorterClip";
    public const string NativeUseAMicrophoneSupportingKhzMonoPcm = "native.UseAMicrophoneSupportingKhzMonoPcm";
    public const string NativeInvalidAudioSample = "native.InvalidAudioSample";
    public const string NativeNone = "native.None";
    public const string NativeAutomaticName = "native.AutomaticName";
    public const string NativeUpload = "native.Upload";
    public const string NativeResolvedText = "native.ResolvedText";
    public const string NativeUnresolvedText = "native.UnresolvedText";
    public const string NativePendingText = "native.PendingText";
    public const string NativeReviewRequested = "native.ReviewRequested";
    public const string NativeDraftText = "native.DraftText";

    public static IReadOnlyList<string> All { get; } =
    [
        HomeHeading, PromptPlaceholder, PromptAccessibleName, AddFiles, PickFiles, PickFolder, WorkspacePlaceholder,
        ModelAndPermissions, SnapButton, VoiceButton, Send, Stop, OpenDocuments, StartupConnecting,
        NavHome, NavScheduled, NavPending, NavExtensions, NavDocuments, NavComputerAssist, NavLibrary, NavNotes,
        TaskDetails, CloseTaskDetails, QueueText, TaskQueue, TaskAccess, ReferenceAdded,
        SearchAllTools, AllTools, ToolCenter, TaskTools, FileTools, CodeTools, ExtensionTools, AccountTools, RefreshTool,
        NavModels, NavWorkspace, NavPlugins, NavUsage, NavTerminalShare, NavGoals, NavSkills, NavMore,
        NavSettings, NavAccount, NavTheme, TitleToggleSidebar, TitleBack, TitleForward, TitleAppMenu,
        MenuNewTask, MenuCommandPalette, MenuTerminal, MenuRefreshHistory, MenuModels, MenuAccountNotifications,
        MenuSettings, MenuMultimodal, MenuPending, MenuLanguage, LanguageSystem, LanguageZhCn,
        LanguageEnUs, LanguageSaved, LanguageSaveFailed, MenuShowOnboarding,
        TrayShow, TrayHide, TrayNewTask, TrayCloseToTray, TrayExit, TrayCloseToTrayEnabled, TrayCloseToTrayDisabled,
        BackgroundNoticeTitle, BackgroundNoticeBody, MinimizeToTray, QuitDirectly, Cancel, QuitConfirmTitle, QuitAnyway,
        QuitActiveTasks, QuitScheduledTasks, QuitActiveAndScheduledTasks, QuitUnknownTasks,
        RecoveryReconnect, RecoveryOpenLogs, RecoveryHealthy, RecoveryDisconnectedRetry, RecoveryDisconnectedManual,
        RecoveryReconnectingAttempt, RecoveryRestarting, RecoveryFatal, RecoveryUnknown,
        DropRejectedHeader, DropReasonEmpty, DropReasonControl, DropReasonNotLocal, DropReasonMissing,
        DropReasonDirectory, DropReasonLink, DropReasonTooLarge, DropReasonTooMany, DropReasonDuplicate,
        DropReadFailed, DropBusy,
        OnboardingTitle, OnboardingIntro, OnboardingAccountTitle, OnboardingAccountBody, OnboardingAccountAction,
        OnboardingVoiceTitle, OnboardingVoiceBody, OnboardingSnapTitle, OnboardingSnapBody, OnboardingTrayTitle,
        OnboardingTrayBody, OnboardingTrayToggle, OnboardingDropTitle, OnboardingDropBody, OnboardingDone,
        OnboardingLater, OnboardingReopenHint,
        StartupLoadingWorkspace,
        StartupConnectionFailed,
        StatusConnected,
        StatusConnectionFailed,
        StatusReconnecting,
        StatusDisconnected,
        StartupConnectionFailedNotice,
        StartupDefaultWorkspaceFailed,
        StartupModelCatalogFailed,
        StartupHistoryFailed,
        StartupAppearanceFailed,
        ServiceNotConnected,
        MoreDragHint,
        MorePinned,
        MoreSearch, MoreEmpty, MoreAvailable,
        MorePin,
        MoreUnpin,
        NavigationLoadFailed,
        NavigationSaveFailed,
        NavigationNoPending,
        NativeTaskUnavailableRefreshTheList,
        NativeEdit,
        NativeFileAndSessionReferences,
        NativeFilesAndVoice,
        NativeAttachmentChip,
        NativeUploadingFilesAndSendingYourMessage,
        NativeUploadOrDeliveryUnconfirmedYourDraftIs,
        NativeDeliveryUnconfirmedYourDraftIsSavedCheck,
        NativeRateMessage,
        NativeLoading,
        NativeSelectTheMessageByNumberUnderTask,
        NativeMessageFeedbackVerified,
        NativeCouldNotConfirmFeedbackReopenItTo,
        NativeUploadFilesAndSend,
        NativeUploadAndSend,
        NativeCancel,
        NativeCodeAndReviews,
        NativeTaskHistory,
        NativeNewTask,
        NativeTaskChangedSelectTheSkillAgain,
        NativeConnectionLostReopenTheTask,
        NativeNameSyncInterruptedRefreshHistoryFromThe,
        NativeDeny,
        NativeAllowOnce,
        NativeConfirm,
        NativeViewOutput,
        NativeAddAWorkspaceFirst,
        NativeImportInto,
        NativeSelectADeepseekChatExportUpTo,
        NativeSelectZipFile,
        NativeImportChats,
        NativeSendToTheCurrentServiceAndCreate,
        NativeImport,
        NativeFileIsEmptyOrExceedsTheSize,
        NativeProcessed,
        NativeImporting,
        NativeAnImportIsInProgressTryAgain,
        NativeWorkspaceRemovedRefreshTheList,
        NativeNoChatsInArchive,
        NativeImportFailedCheckTheArchiveAndSupported,
        NativeImportedSkippedOverLimit,
        NativeIncompleteResultsCheckTaskHistoryBeforeRetrying,
        NativeTerminalCountChangedToRefreshTheList,
        NativeCheckSharingIdentity,
        NativeIdentityVerified,
        NativeSignInExpired,
        NativeThisRelayDoesNotSupportAuthentication,
        NativeIdentityUnverified,
        NativeCheckTaskSharingPermissions,
        NativeSharingAllowed,
        NativeCheckTheRelayAndAccountPermissions,
        NativeAccessHistory,
        NativeNoRecords,
        NativeClose,
        NativeGuestPluginPermissions,
        NativeAllowExtensionToCallAHostMethod,
        NativeSessionNextensionNversionN,
        NativeRunNmethodNarguments,
        NativeAllowThisCall,
        NativeLocalExtension,
        NativeMeasureRegistryResponseTimesOnTheHost,
        NativeCheckRegistries,
        NativeAwaitingResults,
        NativeProbesDisabledOrNoRegistriesAvailable,
        NativeFastestResponse,
        NativeUnrecognizedRegistryAddress,
        NativeWaitingForInventorySync,
        NativeClientInspection,
        NativePublishLocalCapabilities,
        NativeReplaceInspectionManifestsForAllClientsOn,
        NativeClearClientManifests,
        NativeClearAllClientManifestsOnThisHost,
        NativeViewResponseStatus,
        NativeRunRequestChangedRefreshToReview,
        NativeRunWithdrawnRefreshToReview,
        NativeDisconnectedLocalExtensionsUnloadedReconnectAndRefresh,
        NativeNoDynamicExtensions,
        NativeManageVersionsOnceATaskRegistersAn,
        NativeSessionCurrentTarget,
        NativeActiveVersionRun,
        NativeStopExtension,
        NativeStopRunOfVersionsWillBeKept,
        NativeViewClientSource,
        NativeLastAttempt,
        NativeHostClient,
        NativeNwaitingForService,
        NativeRejectRun,
        NativeRejectTheRequestToRunVersion,
        NativeLoadedLocally,
        NativeApproveThisVersionAndRun,
        NativeLoadThisVersionLocally,
        NativeSwitchAndLoad,
        NativeRunAndLoad,
        NativeHostCodeWillRunAndMayReplace,
        NativeTheCurrentRunMayBeReplaced,
        NativeRequestN,
        NativeApprovalAppliesOnlyToThisVersionRestricted,
        NativeNativeControlsUnloadWhenYouLeaveOr,
        NativeSwitchToThisVersion,
        NativeRunThisVersion,
        NativeRunVersionOnTheHostThisMay,
        NativeDeleteExtension,
        NativeStopAndDeleteAllVersionsInSession,
        NativeLoadingTaskStatus,
        NativeMarkAsRead,
        NativeMarkAsUnread,
        NativeForThisTask,
        NativeReadStatusChangedRefreshToVerify,
        NativeReadThroughTurn,
        NativeMarkedUnread,
        NativeReadTurnsCompleted,
        NativeLastTurnFailed,
        NativeUnread,
        NativeRead,
        NativeCannotLoadReadStatusRefreshToRetry,
        NativeReadStatusSyncInterruptedRefreshToRetry,
        NativeLoadingToolResult,
        NativeThisTaskInstanceDidNotRetainThe,
        NativeResultStreamEndedReopenItToCheck,
        NativeCouldNotLoadTheResultCloseAnd,
        NativeUncategorized,
        NativeTaskOutcome,
        NativeInstructionFollowing,
        NativeInteraction,
        NativeReliability,
        NativeResourceUsage,
        NativeSecurityPrivacyAndPermissions,
        NativeOther,
        NativeTaskFeedback,
        NativeEachSubmissionIsRecordedInTaskHistory,
        NativeWriteFeedback,
        NativeTaskFeedbackVerified,
        NativeMessageRatingsUnavailableRefreshToRetry,
        NativeTaskFeedbackText,
        NativeRequestTaskReview,
        NativeAssistantMessage,
        NativeHelpful,
        NativeUnhelpful,
        NativeNfeedbackDetails,
        NativeRate,
        NativeEditOrWithdraw,
        NativeNoAssistantMessagesToRateOnThis,
        NativeToolResults,
        NativeViewLiveResult,
        NativeLoadEarlierRecords,
        NativeHelpfulText,
        NativeUnhelpfulText,
        NativeCategory,
        NativeDetailsOptional,
        NativeSubmittingRequestsAReviewAndMayInclude,
        NativeSubmitToSaveYourRatingAndComments,
        NativeMessageFeedback,
        NativeConfirmSubmission,
        NativeConfirmWithdrawal,
        NativeHostFileOrFolder,
        NativeEnterAFullPath,
        NativeReferenceInMessage,
        NativeFileFolderOrSessionName,
        NativeFindFilesAndSessions,
        NativeNoMatchingFiles,
        NativeReference,
        NativeOpenWith,
        NativeNoMatchingSessions,
        NativeReferenceSession,
        NativeOpenATaskToFindFilesAnd,
        NativeSelectAHostFolder,
        NativeReferenceThisFolder,
        NativeCheckReferencePath,
        NativeAddedToDraftReturnToTheWorkspace,
        NativeTaskChangedOrSendingReopenFilesAnd,
        NativeEnterAFullPathText,
        NativeThisHostCannotOpenDesktopApplications,
        NativeTheHostAcceptedTheRequest,
        NativeOpenWithDefaultApp,
        NativeShowInFolder,
        NativeDefaultApp,
        NativeOpenWithText,
        NativeBrowseEnteredDirectory,
        NativeHomeFolder,
        NativeUpOneLevel,
        NativeNewSubfolderName,
        NativeNewFolder,
        NativeEnterASingleFolderName,
        NativeConfirmNewFolder,
        NativeCreate,
        NativeCreatedAndOpened,
        NativeCreationUnconfirmedCheckTheParentFolder,
        NativePartialListingEnterAFullPathTo,
        NativeOpenSelectedDirectory,
        NativeSelectADirectoryFirst,
        NativeEnterAValidCommentAndLineNumber,
        NativeUnsupportedOnThisPlatform,
        NativeOperationFailedCheckPermissionsAndRefresh,
        NativeChangesUpdatedRefreshAndReviewAgain,
        NativeWriteStatusUnknownRefreshAndVerifyBefore,
        NativeSubmittedStatusWillUpdateAfterSync,
        NativeSubmittedRefreshToVerifyTheResult,
        NativeNNmergeStatusReview,
        NativeMarkReadyForReview,
        NativeAutoMergeEnabled,
        NativeDisableAutoMerge,
        NativeMerge,
        NativeEnableAutoMerge,
        NativeUpdateBranch,
        NativeViewChecks,
        NativeReviewers,
        NativeCommits,
        NativeFileDifferences,
        NativeDiscussionAndReview,
        NativeChecks,
        NativeShowingSomeChecks,
        NativeRerunFailedChecks,
        NativeInvited,
        NativeInviteAgain,
        NativeShowingSomeReviewers,
        NativeNoReviewers,
        NativeFindReviewers,
        NativeFindCandidates,
        NativeInvite,
        NativeNoMatchingCandidates,
        NativeCommitsUnavailableOnThisPlatform,
        NativeShowingSomeCommits,
        NativeNoCommits,
        NativeFirstCommitInclusive,
        NativeLastCommitInclusive,
        NativeCompareSelectedCommits,
        NativeSelectFirstAndLastCommits,
        NativeNoFileDifferences,
        NativeNoTextDiffAvailableForThisFile,
        NativeReadFullFile,
        NativeReadMarkersUnavailableOnThisPlatform,
        NativeNoMarkerAvailable,
        NativeContentChanged,
        NativeGetReadStatus,
        NativeAddLineComment,
        NativeThisAccountCannotReviewTheChange,
        NativeFileVersion,
        NativeNewVersion,
        NativeOldVersion,
        NativeStartLine,
        NativeEndLineOptionalForOneLine,
        NativeLineComment,
        NativePostLineComment,
        NativeAddToPendingReview,
        NativePendingReviewComments,
        NativeDiscardPendingReviewAndComments,
        NativeReviewComments,
        NativeApprove,
        NativeRequestChanges,
        NativeComment,
        NativeSubmitPendingCommentsAnd,
        NativeShowingSomeDiscussions,
        NativeNoDiscussions,
        NativeResolved,
        NativeUnresolved,
        NativeAnonymous,
        NativePending,
        NativeCommentText,
        NativeSaveChanges,
        NativeDeleteComment,
        NativeReply,
        NativePostReply,
        NativeAddReplyToPendingReview,
        NativeReopenDiscussion,
        NativeResolveDiscussion,
        NativeChangeRequestUrl,
        NativeTrackChangeRequest,
        NativeLinkTheUrlToThisTask,
        NativeEnterAValidChangeRequestUrl,
        NativeRefreshProviderStatus,
        NativeViewChangeSummariesForAccessibleTasks,
        NativeNoChanges,
        NativeCouldNotReadStatus,
        NativeOpenChangeDetails,
        NativeNoMatchingProvider,
        NativeLoadingChangeStatus,
        NativeStopTracking,
        NativeNoChangeRequestsTrackedForThisTask,
        NativeVersionOrLinkChangedReopenDetails,
        NativeSyncFailedCheckProviderConnectionAndRefresh,
        NativeSyncInterruptedRefreshThePage,
        NativeSyncingChangeRequests,
        NativeChangeScope,
        NativeUnstaged,
        NativeStaged,
        NativeAllUncommitted,
        NativeCompareBranches,
        NativeFindBranchToCompare,
        NativeLeaveBlankToListBranches,
        NativeViewBranch,
        NativeComparisonBase,
        NativeCurrentWorkspace,
        NativeAutomatic,
        NativeFindABranch,
        NativeFindABase,
        NativeBranchesAndCommits,
        NativeLoadCommits,
        NativeCommitListTruncated,
        NativeNoCommitsToCompare,
        NativeCompareSelectedCommitsText,
        NativeEndCommitMustBeAtOrAfter,
        NativeLoadChanges,
        NativeBackToWorkspace,
        NativeUndoLastStagingOperation,
        NativeRestoreStagedContentForThesePathsAnd,
        NativeFiles,
        NativeNbase,
        NativeNMoreUntrackedFilesOmitted,
        NativeFilterChanges,
        NativeAllFiles,
        NativeApplyFilter,
        NativeFiltering,
        NativeMatchingFiles,
        NativeFilterFailedReloadChanges,
        NativeChangedFiles,
        NativeThisCannotBeUndoneUntrackedFilesWill,
        NativeStageFiles,
        NativeUnstageFiles,
        NativeUntracked,
        NativeAdded,
        NativeDeleted,
        NativeRenamed,
        NativeModified,
        NativeBinaryFile,
        NativeSubmodule,
        NativeLargeFileLimitedDiff,
        NativeStageFile,
        NativeUnstageFile,
        NativeDeleteUntrackedFile,
        NativeDiscardUnstagedChanges,
        NativeShowMatchingHunksOnly,
        NativeShowFullDiff,
        NativeReadNewFile,
        NativeCurrentDirectoryIsOutsideAGitRepository,
        NativeCheckingRepository,
        NativeCheck,
        NativeSignInStatus,
        NativeSignedIn,
        NativeSignInRequired,
        NativeServiceUnavailable,
        NativeManageWorktrees,
        NativeDirectoryOrBranchChangedRefresh,
        NativeNoCheckoutForThisBranchUseBranch,
        NativeDiffExceedsTheHostLimitNarrowThe,
        NativeNoCommonAncestorChooseAnotherBase,
        NativeFailedToLoadLocalChangesCheckThe,
        NativeFileChangedReviewTheDiffAgain,
        NativeADirectoryReplacedTheFileCheckThe,
        NativeBranchAlreadyExistsChooseAnotherName,
        NativeInvalidBranchName,
        NativeTaskBusyTryLater,
        NativeOperationUnconfirmedVerifyStatus,
        NativeOutcomeUnknownVerifyStatus,
        NativeHostAcceptedTheOperation,
        NativeRefreshToVerifyTheResult,
        NativeRequestedBase,
        NativeCreating,
        NativeStopCreation,
        NativeStopCreationAndKeepPendingMessagesQueued,
        NativeRetryCreation,
        NativeFetchTheBranchAgainCreateTheWorktree,
        NativeUseFetchedBranch,
        NativeCreateFromExistingReferencesWithoutFetching,
        NativeWithdrawRequest,
        NativeWithdrawTheWorktreeRequestAndUseThe,
        NativeWorktreesRequireAGitRepository,
        NativeWorkspaceIsReadOnly,
        NativeRepositoryOutsideWritableRoots,
        NativeCannotRequestAnotherWorktreeForThisTask,
        NativeRestoring,
        NativeMissingWorktreeDirectory,
        NativeOriginalBranchDeletedRecreateItFromThe,
        NativeUseExistingBranch,
        NativeUnknownBranchStatus,
        NativeRestoreWorktree,
        NativeCheckOutToAndResumeQueuedMessages,
        NativeContinueInOriginalProject,
        NativeTheTaskWillLeaveThisWorktreeAnd,
        NativeCheckArchiveCleanup,
        NativeWaitingForCleanup,
        NativeNoCleanupRecords,
        NativeWorktreeRemoved,
        NativeWorktreeRetained,
        NativeCleanupFailedCheckTheDirectory,
        NativeAwaitingCleanup,
        NativeNewBranchName,
        NativeLeaveBlankForAutomaticNaming,
        NativeFindStartingBranch,
        NativeStartingBranch,
        NativeCurrentHead,
        NativeFindBranch,
        NativeNoMatchingBranches,
        NativeEditWorktreeRequest,
        NativeRequestWorktree,
        NativeConfirmWorktreeRequest,
        NativeBaseNnewBranchNcreateAndEnterThe,
        NativeConfirmText,
        NativeCommitHistoryUnavailable,
        NativePartialCommitList,
        NativeNoCommitsToView,
        NativeStartCommit,
        NativeEndCommit,
        NativeViewSelectedRange,
        NativeEndCommitMustBeAtOrAfterText,
        NativeViewDiff,
        NativeCannotLoadReadStatusReopenTheDiff,
        NativePartialReadMarkers,
        NativeChangedFilesText,
        NativeMarkUnread,
        NativeMarkViewed,
        NativeTextDiffUnavailableForBinaryFilesLarge,
        NativeReadThisVersion,
        NativeSelectLine,
        NativePostLineCommentNow,
        NativeAddToPendingReviewText,
        NativeNpendingReviewComments,
        NativeReviewCommentsText,
        NativeSubmitComment,
        NativeApproveChanges,
        NativeRequestChangesText,
        NativeDiscardPendingReview,
        NativePartialDiscussionList,
        NativeOutdated,
        NativeDiscussionStatus,
        NativeCommentAuthorAndTime,
        NativeEditComment,
        NativeSaveComment,
        NativeEditCommentText,
        NativeReplyToDiscussion,
        NativeAddPendingReply,
        NativeLinkNextMessageToThisChange,
        NativeNtaskNreplaceTheStagedChangeForThis,
        NativeClearStagedChange,
        NativeTaskNclearAnyStagedChangeReference,
        NativeMarkReadyForReviewText,
        NativeUpdateBranchText,
        NativeAutoMergeEnabledText,
        NativeMergeNow,
        NativeEnableAutoMergeText,
        NativeBranchAndTaskActions,
        NativeReviewerStatus,
        NativePartialReviewerList,
        NativeFindReviewerByLoginOrName,
        NativeFindReviewer,
        NativeNoCandidates,
        NativeRequestReview,
        NativeLinkedIssuesN,
        NativeDescription,
        NativeCouldNotLoadDescriptionReopenDescriptionAnd,
        NativeCouldNotLoadActivityReopenDescriptionAnd,
        NativeActivityUnavailable,
        NativePostComment,
        NativePartialActivityList,
        NativeChecksText,
        NativeBackToReviews,
        NativeOpenReview,
        NativeEnterAChangeRequestUrl,
        NativeRepositoryHostOwnerRepositoryBlankForAll,
        NativeSearchLoadedTitlesAuthorsOrUrls,
        NativeReviewScope,
        NativeRequestedFromMe,
        NativeCreatedByMe,
        NativeInvolvingMe,
        NativeAwaitingMyReviewAcrossRepositories,
        NativeNoProviderAvailableCheckRepositoryAndExtension,
        NativeFilterUnsupportedByThisHost,
        NativeLoadFailedResultsMayBeStale,
        NativeMatchesLoaded,
        NativeDraft,
        NativeView,
        NativeRefreshRepositories,
        NativeNewCommitsRefreshTheChangeRequestTo,
        NativeReviewConnectionClosedRefreshTheRequest,
        NativeReviewDisconnectedRefreshTheRequest,
        NativeRefreshChangeRequest,
        NativeCouldNotLoadChangeRequestCheckAccess,
        NativeN,
        NativeReviewChecksMergeUnresolved,
        NativeDescriptionAndActivity,
        NativeDiscussAndSubmitReview,
        NativeCheckResults,
        NativeCommitHistory,
        NativeEnterContentFirst,
        NativeCommitsChangedRefreshAndReviewAgain,
        NativeProviderRefusedTheActionCheckPermissionsAnd,
        NativeOutcomeUnknownRefreshAndVerifyBeforeRetrying,
        NativeServiceAcceptedTheOperation,
        NativeServiceAcceptedTheOperationRefreshToVerify,
        NativeExtensionActivationUnconfirmedRefreshToCheck,
        NativeUpdatesInterruptedRefreshToRetry,
        NativeConnecting,
        NativeRunning,
        NativeCompleted,
        NativeFailed,
        NativeEnded,
        NativeEarlierOutputExpired,
        NativeShowingRecentOutputOnlyN,
        NativeLocalChanges,
        NativeChangeRequests,
        NativeCodeReview,
        NativeFilesAndReferences,
        NativeOfficePreview,
        NativeVoiceAndNarration,
        NativeMessageFeedbackText,
        NativeRelatedTaskUsage,
        NativeAvailableSkills,
        NativeUpcoming,
        NativeExtensionRuntime,
        NativeInteractiveComponents,
        NativeSearchAndWebAccess,
        NativeViewLocalChangesAndManageRequestsAnd,
        NativeChatImport,
        NativeCreateTasksFromADeepseekZipExport,
        NativeSearchTaskSkills,
        NativeInsertIntoDraft,
        NativeNoMatchingSkills,
        NativeWebSearch,
        NativeReadWebPages,
        NativeSavedServiceUnavailable,
        NativeSave,
        NativeSettings,
        NativeSelectAnAvailableService,
        NativeComponents,
        NativeNoInteractiveComponentsAvailable,
        NativeTasksLoadedTurns,
        NativeMainTask,
        NativeSubtask,
        NativeTurnsStepsNTokens,
        NativeNoScheduledTasksRunning,
        NativeConnectingSharedChannel,
        NativeRequestingDocumentLease,
        NativeSelection,
        NativeZoomPercentage,
        NativeSheet,
        NativeSlide,
        NativeDisplayUpdateFailedReopenTheDocument,
        NativeShowingSharedFrames,
        NativeShowingStaticPreview,
        NativePositionTwipsAreaTwips,
        NativePlaybackInterruptedShowingStaticPreview,
        NativeWaitingForSlides,
        NativeNoSlidesReceivedShowingStaticPreviewReconnect,
        NativePresentationEnded,
        NativePresentingSlide,
        NativePausedOnSlide,
        NativeReconnecting,
        NativeChannelUnavailableTryLater,
        NativeDocumentConnected,
        NativeDocumentEngineStoppedReopenTheDocument,
        NativeSharedFramesUnavailableShowingStaticPreviewReconnect,
        NativeReconnectChannel,
        NativeRequestSharedFrame,
        NativeStartPresentation,
        NativePreviousSlide,
        NativeNextSlide,
        NativePause,
        NativeResume,
        NativeStop,
        NativeResizePresentation,
        NativeStartStreaming,
        NativeStopStreaming,
        NativeSwitch,
        NativeApplyZoom,
        NativeMoveUp,
        NativeMoveDown,
        NativeMoveLeft,
        NativeMoveRight,
        NativeStartOfDocument,
        NativeEndOfDocument,
        NativeSelectAll,
        NativeNext,
        NativeCellOrRange,
        NativeSelectRange,
        NativeViewRowAndColumnHeaders,
        NativeReadText,
        NativeReadHtml,
        NativeCopySelection,
        NativeCopyTheSelectedPlainTextToThe,
        NativeSelectionCopied,
        NativeOpenAWorkspaceSessionToPreviewOffice,
        NativeWorkspaceFilePath,
        NativeExampleReportsBudgetXlsx,
        NativeCheckingPreviewService,
        NativeReleaseUnconfirmedLeaseInterrupted,
        NativeInteractivePreviewSupportsDocxXlsxAndPptx,
        NativeEnterAWordExcelOrPowerpointPath,
        NativeOpening,
        NativeLoadingFonts,
        NativeStartingDocumentEngine,
        NativeReadingDocument,
        NativeInteractivePreviewFailedRetryOrOpenPdf,
        NativeConversionFailedCheckTheFilePermissionsAnd,
        NativeInteractivePreview,
        NativePdfPreview,
        NativeClosePreview,
        NativeClosed,
        NativeInteractivePreviewUnavailableOnThisHostTry,
        NativeInteractivePreviewDisabled,
        NativeViewDocumentsSpreadsheetsAndPresentationsInThe,
        NativeCannotConnectToInteractivePreviewTryPdf,
        NativePage,
        NativeMissingFonts,
        NativePreviousPage,
        NativeNextPage,
        NativeAnswerAddedToTask,
        NativeQuestionClosedCheckRecentMessages,
        NativeInitializeDefaultModel,
        NativeKeepTheAccountDefaultIfValidOtherwise,
        NativeNoDefaultModelAvailable,
        NativeDefaultModelIs,
        NativeViewEarlierRecords,
        NativeRefreshForNewRecords,
        NativeYou,
        NativeAssistant,
        NativeSystem,
        NativeNoConversationsHere,
        NativeBlockPluginAccess,
        NativeAllowSelectedActionsOnly,
        NativeAllowAllPluginsAndFutureActions,
        NativeNoPluginsToAuthorize,
        NativeChangesAffectAllVisitorsToThisLink,
        NativeSaveGuestAccess,
        NativeSharingPermissionsChangedRefreshAndSelectAgain,
        NativeGuestAccessSaved,
        NativeVerifyGuestAccess,
        NativeRecording,
        NativeUpToFSecondsConfirmToSend,
        NativeStopAndTranscribe,
        NativeDiscardRecording,
        NativeRecordingEnded,
        NativeIncompleteRecordingTryAgain,
        NativePreparingAudio,
        NativeReadAloud,
        NativePlaybackFailedCheckAudioOutput,
        NativeNoNarrationServiceAvailable,
        NativeVoice,
        NativePreviewLanguage,
        NativeChinese,
        NativeJapanese,
        NativeSaveVoice,
        NativeUseThisVoiceForFutureNarration,
        NativeVoiceSavedAndVerified,
        NativeNarrationSignIn,
        NativePreview,
        NativeSynthesizingTheExampleMayIncurChargesContinue,
        NativePlayingPreview,
        NativeAssistantRepliesInTheLastMessages,
        NativeReadSelectedReply,
        NativeReadingThisReplyWithTheSavedVoice,
        NativeNoReadableTextInThisReply,
        NativeSynthesizingPart,
        NativePlayingPart,
        NativeCurrentVoice,
        NativeSignInOrConfigureAnApiKey,
        NativeNarrationUnavailableRefresh,
        NativeOpenATaskToReadRepliesAloud,
        NativeNoRecentRepliesToReadAloud,
        NativeVoiceInput,
        NativeTranscribeAudioIntoAnEditableDraft,
        NativeCheckTheVoiceExtensionAndRefresh,
        NativeReadRepliesAloud,
        NativeChooseAVoiceAndPlayTaskReplies,
        NativeCouldNotLoadNarrationOrRepliesRefresh,
        NativeAllowDesktopMicrophoneAccessInWindowsPrivacy,
        NativeReplyOrVoiceChangedRefreshAndSelect,
        NativeSynthesisFailedCheckSignInAndAccount,
        NativeNarrationRetry,
        NativeNarrationQuota,
        NativeNarrationText,
        NativeTranscriptionFailedCheckServiceAndSignIn,
        NativeInvalidRecordingFormatOrDurationRecordAgain,
        NativeUnconfirmedVoiceOperationRefreshToCheck,
        NativeVoiceOperationIncompleteCheckAudioDevicesAnd,
        NativeNoTranscriptionServiceAvailable,
        NativeTranscriptionService,
        NativeCloud,
        NativeLocal,
        NativeRecognitionLanguage,
        NativeDownloadSource,
        NativeTranscript,
        NativeSaveTranscriptionSettings,
        NativeSaveTheSelectedServiceAndLanguageTo,
        NativeTranscriptionSettingsSavedAndVerified,
        NativePrepareTranscription,
        NativeLocalTranscriptionMayDownloadAModelAnd,
        NativeCancelSetup,
        NativeStopPreparingThisService,
        NativeStartRecording,
        NativeAppendToTaskDraft,
        NativeAppendTheTranscriptToYourExistingDraft,
        NativeAddedToDraftReturnToTheWorkspaceText,
        NativeTaskChangedOrSendingCopyTheTranscript,
        NativeServiceUnavailableSelectAnother,
        NativeCloudText,
        NativeLocalText,
        NativeReady,
        NativeWakeWhenRecording,
        NativeWakingUp,
        NativeSetupRequired,
        NativeChecking,
        NativeLoadingText,
        NativeDownloadingFMb,
        NativeCanceling,
        NativeCanceled,
        NativeSetupFailedCheckNetworkAndDiskSpace,
        NativeServiceUnavailableText,
        NativeResetThisGroup,
        NativeClearAllCustomSettingsIn,
        NativeResetDefaults,
        NativeEditByGroup,
        NativeOpenSettingsFileInLocalEditor,
        NativeUsingDefaults,
        NativeUnauthorizedClientName,
        NativeClientExecutionLimitExceeded,
        NativeClientTextTooLong,
        NativeOnlyTheSlotsServiceIsAvailable,
        NativeMissingClientApplyFunction,
        NativeUnauthorizedClientMember,
        NativeSlotNameOrCountExceedsLimit,
        NativeSlotNameMismatch,
        NativeHostCallLimitExceeded,
        NativeHostArgumentsTooLarge,
        NativeUnauthorizedClientCapability,
        NativeHostAcceptsJsonArgumentsOnly,
        NativeUnsupportedClientSyntaxOrCapability,
        NativeClientSourceTooLarge,
        NativeHostCallCanceled,
        NativeHostResultUnconfirmedRefreshStatus,
        NativeHostCallFailedCheckRunAndMethod,
        NativeClientOperationFailedLocalControlsRemoved,
        NativeUnauthorizedOperationBlockedLocalControlsRemoved,
        NativeUnsupportedNativeSlot,
        NativeSlotRenderingFailedLocalControlsRemoved,
        NativeLocalControlsRemovedRefreshToVerifyThe,
        NativeTooManyNativeControlsOrNestingLevels,
        NativeExtensionChangedOrAlreadyRunningLocallyVerify,
        NativeHostStartupFailed,
        NativeHostStartupFailedCheckRunStatus,
        NativeRunIdChangedRefreshStatus,
        NativeCannotLoadClientSource,
        NativeRequestExpired,
        NativeActivationMismatchRefreshToCheck,
        NativeVersionLoadedLocally,
        NativeRunWithdrawn,
        NativeExtensionChangedVerifyAndRetry,
        NativeVersionOrRequestUnavailable,
        NativeRequestExpiredText,
        NativeHostOperationIncompleteCheckTheRunStatus,
        NativeStatusVerified,
        NativeStateMismatchCheckTheCurrentVersion,
        NativeLocalInspectionCapabilitiesUnpublished,
        NativeLocalManifestSentWaitingForAQuery,
        NativeEmptyManifestSent,
        NativeLastLocalQueryReceived,
        NativeLastQueryExpiredOrUndelivered,
        NativeLocalInspectionReplyFailedCheckConnection,
        NativeReasoningMessage,
        NativeFeedbackMismatchRefreshToVerify,
        NativeWithdrawalUnconfirmedRefreshToCheck,
        NativeTaskFeedbackUnconfirmedRefreshToCheck,
        NativeFeedbackReceivedRefreshToVerifyBeforeResubmitting,
        NativeFeedbackChangedElsewhereReopenItToCheck,
        NativeTaskUnavailableReopenIt,
        NativeAssistantMessageMissingRefreshHistory,
        NativeShortenTheDescriptionToBytes,
        NativeEnterADescriptionOrRemoveWhitespace,
        NativeFeedbackRejectedRefreshToCheck,
        NativeEnterASingleFolderNameText,
        NativeCreatedFolderMismatch,
        NativeUploadReceiptMismatch,
        NativeMessageReceiptUnconfirmed,
        NativeFilterResultsInterrupted,
        NativeEnterHostOwnerRepositorySuchAsGithub,
        NativeUsingPagePreviewForOffice,
        NativePreviewExceedsSizeLimit,
        NativeDocumentEngineExpiredReopenTheDocument,
        NativeRowColumn,
        NativeSharedFramesUnavailableReconnectLater,
        NativeStopStreamingFirst,
        NativeSharedChannelDisconnectedReconnect,
        NativeSharedChannelClosed,
        NativeSharedViewportPendingRetry,
        NativeSharedFrameTimedOut,
        NativeSharedFrameSizeMismatch,
        NativeDocumentReceiverAlreadyAttached,
        NativeCannotReadSharedDocumentHandle,
        NativeOfficeChannelDisconnected,
        NativeOfficeTextureReadFailed,
        NativeInvalidSharedHandle,
        NativeFrameAcknowledgementTimedOut,
        NativeDDSharedTexturesRequireWindows,
        NativeNoAvailableDDHardwareAdapterX,
        NativeInvalidTextureHandle,
        NativeDDDimensionsFormatOrFlagsDiffer,
        NativeDDTextureMutexTimedOut,
        NativeAcquiresyncFailedXX,
        NativeInvalidDDMappedRowLength,
        NativeFailedXX,
        NativeMissingSpeechServiceData,
        NativeVoiceSettingsMismatchRefresh,
        NativeNoSpeechRecognizedRecordAgain,
        NativeVoiceMismatchRefresh,
        NativeIncompleteAudioFrame,
        NativeInvalidRecordingLimit,
        NativeIncompleteRecording,
        NativeIncompleteAudioSamples,
        NativeRecordingTooLongTryAShorterClip,
        NativeUseAMicrophoneSupportingKhzMonoPcm,
        NativeInvalidAudioSample,
        NativeNone,
        NativeAutomaticName,
        NativeUpload,
        NativeResolvedText,
        NativeUnresolvedText,
        NativePendingText,
        NativeReviewRequested,
        NativeDraftText,
    ];
}
