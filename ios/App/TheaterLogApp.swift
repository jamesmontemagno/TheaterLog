import SwiftUI
import SwiftData
// SentrySDK.metrics is a mutable static that predates strict concurrency checking.
@preconcurrency import Sentry
import TheaterLogCore

@main
struct TheaterLogApp: App {
    @UIApplicationDelegateAdaptor(PushAppDelegate.self) private var pushDelegate
    @State private var model: AppModel?
    @AppStorage(AppTheme.preferenceKey, store: AppTheme.preferences) private var themeName = AppTheme.automatic.rawValue
    private let startupError: String?

    init() {
        #if DEBUG
        let isolated = ProcessInfo.processInfo.arguments.contains("-ui-testing")
        #else
        let isolated = false
        #endif
        if !isolated && !AppConfiguration.demoMode &&
            ProcessInfo.processInfo.environment["XCTestConfigurationFilePath"] == nil {
            Self.configureSentry()
        }
        do {
            #if DEBUG
            if isolated && !ProcessInfo.processInfo.arguments.contains("-ui-testing-preserve-appearance") {
                AppTheme.preferences.removeObject(forKey: AppTheme.preferenceKey)
            }
            let demo = isolated ? ProcessInfo.processInfo.arguments.contains("-ui-testing-demo") : AppConfiguration.demoMode
            #else
            let demo = AppConfiguration.demoMode
            #endif
            if demo {
                _model = State(initialValue: try AppModel.demo())
            } else {
                let store = try LocalStore(inMemory: isolated)
                #if DEBUG
                if isolated && ProcessInfo.processInfo.arguments.contains("-ui-testing-diary") {
                    try UITestFixture.seed(store)
                }
                if isolated && ProcessInfo.processInfo.arguments.contains("-ui-testing-invite") {
                    let arguments = ProcessInfo.processInfo.arguments
                    try UITestFixture.seedCircle(store, disabled: arguments.contains("-ui-testing-invite-disabled"),
                                                 member: arguments.contains("-ui-testing-invite-member"))
                }
                if isolated && ProcessInfo.processInfo.arguments.contains("-ui-testing-circle-limit") {
                    try UITestFixture.seedCircleLimit(store)
                }
                #endif
                let appModel = AppModel(store: store, isolated: isolated)
                #if DEBUG
                if isolated && ProcessInfo.processInfo.arguments.contains("-ui-testing-recovery-code") {
                    appModel.recoveryCode = .init(identityId: "ui-test-identity", code: "ui-test-recovery-code-not-a-credential")
                }
                if isolated && ProcessInfo.processInfo.arguments.contains("-ui-testing-revoked") {
                    appModel.errorMessage = AppModel.revokedCredentialMessage
                }
                if isolated && ProcessInfo.processInfo.arguments.contains("-ui-testing-pending-circle-invite") {
                    appModel.isAuthenticated = true
                    appModel.pendingCircleInvite = "ABCDEFGH"
                }
                #endif
                _model = State(initialValue: appModel)
            }
            startupError = nil
        } catch {
            _model = State(initialValue: nil)
            startupError = error.localizedDescription
        }
    }

    private static func configureSentry() {
        guard let dsn = Bundle.main.object(forInfoDictionaryKey: "SENTRY_DSN") as? String,
              !dsn.isEmpty, !dsn.contains("$(") else { return }
        SentrySDK.start { options in
            options.dsn = dsn
            options.sendDefaultPii = false
            options.enableNetworkBreadcrumbs = false
            options.enableCaptureFailedRequests = false
            // API calls are traced by SentryTransport with identifier-free routes; never auto-record URLs.
            options.enableNetworkTracking = false
            options.tracesSampleRate = 1.0
        }
        SentrySDK.logger.info("TheaterLog launched")
    }

    var body: some Scene {
        let theme = AppTheme(rawValue: themeName) ?? .automatic
        WindowGroup {
            if let model {
                RootView()
                    .environment(model)
                    .environment(\.appTheme, theme)
                    .modelContainer(model.store.container)
                    .preferredColorScheme(theme.preferredColorScheme)
                    .font(.system(.body, design: theme.isRetro ? .serif : .default))
                    .tint(.cinemaGold)
                    .task { [model] in
                        pushDelegate.onToken = { [weak model] token in Task { await model?.receivePushToken(token) } }
                        pushDelegate.onFailure = { [weak model] in
                            guard model?.canUsePush == true else { return }
                            model?.pushError = "Device notification registration failed. Retry in Settings."
                        }
                        pushDelegate.onOpen = { [weak model] membership in
                            guard model?.canUsePush == true else { return }
                            model?.pendingPushMembership = membership
                        }
                        await model.start()
                    }
            } else {
                ContentUnavailableView("Your diary is safe", systemImage: "externaldrive.badge.exclamationmark",
                    description: Text("The local store could not open. No data was reset. Restart the app or contact support.\n\(startupError ?? "")"))
                    .preferredColorScheme(theme.preferredColorScheme)
            }
        }
    }
}

/// Sentry tracing, metrics, and logs for API calls. Spans and metrics use a route template such as
/// "GET /groups/*/feed"; identifiers, query strings, and bodies are never recorded.
struct SentryTransport: HTTPTransport {
    private static let knownSegments: Set<String> = [
        "api", "v1", "identity", "recover", "me", "groups", "join", "membership", "shares", "owner", "name", "invite",
        "feed", "members", "wishlist", "viewings", "reaction", "comments", "movies", "stats", "search", "upcoming",
        "details", "diary", "sync", "matches", "wrapped"
    ]
    private let inner: any HTTPTransport

    init(inner: any HTTPTransport = SessionTransport()) { self.inner = inner }

    func data(for request: URLRequest) async throws -> (Data, HTTPURLResponse) {
        guard SentrySDK.isEnabled else { return try await inner.data(for: request) }
        let route = (request.httpMethod ?? "GET") + " " + Self.route(request.url)
        let span: any Span = SentrySDK.span?.startChild(operation: "http.client", description: route)
            ?? SentrySDK.startTransaction(name: route, operation: "http.client", bindToScope: true)
        var traced = request
        traced.setValue(span.toTraceHeader().value(), forHTTPHeaderField: "sentry-trace")
        let started = Date()
        do {
            let result = try await inner.data(for: traced)
            Self.record(route, span, status: result.1.statusCode, milliseconds: Date().timeIntervalSince(started) * 1000)
            return result
        } catch {
            Self.record(route, span, status: 0, milliseconds: Date().timeIntervalSince(started) * 1000)
            throw error
        }
    }

    static func route(_ url: URL?) -> String {
        "/" + (url?.pathComponents ?? []).filter { $0 != "/" }
            .map { knownSegments.contains($0) ? $0 : "*" }.joined(separator: "/")
    }

    private static func record(_ route: String, _ span: any Span, status: Int, milliseconds: Double) {
        let outcome = (200..<400).contains(status) ? "ok" : (400..<500).contains(status) ? "rejected" : "error"
        SentrySDK.metrics.count(key: "theaterlog.client.request", value: 1,
                                attributes: ["route": route, "status": status, "outcome": outcome])
        SentrySDK.metrics.distribution(key: "theaterlog.client.duration", value: milliseconds, unit: .millisecond,
                                       attributes: ["route": route, "status": status, "outcome": outcome])
        if status == 0 {
            SentrySDK.logger.warn("API request could not reach the server",
                                  attributes: ["route": route, "duration_ms": milliseconds])
        } else if status >= 400 {
            SentrySDK.logger.warn("API request was rejected",
                                  attributes: ["route": route, "status": status, "duration_ms": milliseconds])
        } else {
            SentrySDK.logger.info("API request completed",
                                  attributes: ["route": route, "status": status, "duration_ms": milliseconds])
        }
        let spanStatus: SentrySpanStatus = switch status {
        case 0: .unavailable
        case ..<400: .ok
        case 401: .unauthenticated
        case 403: .permissionDenied
        case 404: .notFound
        case 429: .resourceExhausted
        case ..<500: .invalidArgument
        default: .internalError
        }
        span.setData(value: status, key: "http.response.status_code")
        span.finish(status: spanStatus)
    }
}

struct RootView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.appTheme) private var theme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var settings = false
    @State private var selectedTab = 0
    @State private var switchNotice: String?
    @State private var inviteToPresent: PendingInvite?
    private struct PendingInvite: Identifiable {
        let id = UUID()
        let code: String
    }
    private var readyInvite: String? {
        guard model.startupComplete, model.isAuthenticated, !model.isDemo, scenePhase == .active,
              !model.editingVisit, !model.isBusy, model.recoveryCode == nil, model.errorMessage == nil,
              inviteToPresent == nil else { return nil }
        return model.pendingCircleInvite
    }
    private var readyToOpen: String? {
        guard model.startupComplete, scenePhase == .active, !model.editingVisit, !model.isSyncing, !model.isBusy,
              model.recoveryCode == nil, model.errorMessage == nil else { return nil }
        return model.pendingPushMembership
    }
    var body: some View {
        @Bindable var model = model
        Group {
            if model.isOpeningDiary {
                DiaryOpeningStatus()
            } else if model.hasIdentity {
                TabView(selection: $selectedTab) {
                    Tab("Circle", systemImage: "person.3.fill", value: 0) {
                        FeedView(showSettings: $settings, isSelected: selectedTab == 0).theaterContentColors(theme: theme)
                    }
                    Tab("Discover", systemImage: "magnifyingglass", value: 1) {
                        SearchView().theaterContentColors(theme: theme)
                    }
                    Tab("Log", systemImage: "plus.circle.fill", value: 2) {
                        SearchView(loggingMode: true).theaterContentColors(theme: theme)
                    }
                    Tab("Diary", systemImage: "ticket.fill", value: 3) {
                        DiaryView().theaterContentColors(theme: theme)
                    }
                }
                .tabBarMinimizeBehavior(.onScrollDown)
                .safeAreaInset(edge: .top, spacing: 0) {
                    if model.isDemo {
                        StatusStrip(text: "Demo mode · sample data · resets on launch", icon: "play.rectangle")
                            .accessibilityIdentifier("demoModeBanner")
                    } else if model.isAuthenticated && !model.isOnline {
                        StatusStrip(text: "Offline · saved changes will sync when connected", icon: "wifi.slash")
                    } else if model.isAuthenticated, let syncError = model.syncError {
                        HStack(spacing: 12) {
                            Label(syncError, systemImage: "arrow.triangle.2.circlepath")
                                .frame(maxWidth: .infinity, alignment: .leading)
                            Button("Retry") { Task { await model.sync() } }
                                .tint(theme.accent)
                                .frame(minWidth: 44, minHeight: 44)
                                .disabled(model.isSyncing || model.isBusy)
                                .accessibilityLabel("Retry sync")
                                .accessibilityIdentifier("retrySync")
                        }
                        .font(.caption).foregroundStyle(theme.accent)
                        .padding(.horizontal, 12).background(.ultraThinMaterial)
                        .accessibilityIdentifier("syncRetryStatus")
                    } else if model.isAuthenticated && model.pendingCount > 0 {
                        let count = model.pendingCount
                        let syncing = model.isSyncing || model.isWishlistSyncing
                        StatusStrip(text: "\(count) changes \(syncing ? "syncing" : "saved on device")",
                                    icon: syncing ? "arrow.triangle.2.circlepath" : "externaldrive")
                    }
                }
            } else {
                WelcomeView().theaterContentColors(theme: theme)
            }
        }
        .alert(model.errorMessage == AppModel.revokedCredentialMessage ? "Credential revoked" : "TheaterLog",
               isPresented: Binding(get: { model.errorMessage != nil }, set: { if !$0 { model.errorMessage = nil } })) {
            if model.hasIdentity && !model.isAuthenticated && !model.isDemo {
                Button("Open Settings") {
                    model.errorMessage = nil
                    selectedTab = 0
                    settings = true
                }
            }
            Button("OK") { model.errorMessage = nil }
        } message: { Text(model.errorMessage ?? "") }
        .sheet(isPresented: Binding(get: { model.recoveryCode != nil }, set: { if !$0 { model.recoveryCode = nil } })) {
            if let recovery = model.recoveryCode {
                RecoveryCodeView(recovery: recovery).theaterContentColors(theme: theme)
            }
        }
        .sheet(item: $inviteToPresent) { invite in
            GroupSetupView(inviteCode: invite.code).theaterContentColors(theme: theme)
        }
        .onOpenURL { url in
            guard !model.isDemo else { return }
            if let code = CircleInviteLink.code(from: url) {
                model.pendingCircleInvite = code
            } else {
                model.errorMessage = "This invite link is invalid. Ask the circle owner for a new link."
            }
        }
        .task(id: readyInvite) {
            guard let code = readyInvite else { return }
            while isPresentingModal {
                do { try await Task.sleep(for: .milliseconds(400)) } catch { return }
            }
            guard !Task.isCancelled, readyInvite == code else { return }
            model.pendingCircleInvite = nil
            if model.directory.canAdd {
                inviteToPresent = PendingInvite(code: code)
            } else {
                model.errorMessage = model.groups.count >= CircleDirectory.limit
                    ? "You can own or join up to five circles in total. Leave or delete a circle to add another."
                    : "This server supports one circle. Update the server to add another."
            }
        }
        .onChange(of: scenePhase) { _, phase in
            if phase == .active { Task { await model.sync() } }
        }
        .task(id: readyToOpen) {
            guard let membership = readyToOpen else { return }
            // Never dismiss an existing draft, recovery sheet or confirmation to open a notification.
            // Keep the tap pending and continue once that presentation closes.
            while true {
                while isPresentingModal {
                    do { try await Task.sleep(for: .milliseconds(400)) } catch { return }
                }
                let target = await model.verifiedPushTarget(membership)
                guard !Task.isCancelled, readyToOpen == membership else { return }
                if isPresentingModal { continue }
                model.pendingPushMembership = nil
                guard let target else { return }
                // The tap is the user's choice of circle: switch without asking, then say so.
                if target.key != model.group?.key {
                    guard !model.editingVisit, model.selectCircle(target) else { return }
                    announceSwitch(to: model.directory.name(for: target))
                }
                openCircle()
                return
            }
        }
        .overlay(alignment: .top) {
            if let switchNotice {
                Label(switchNotice, systemImage: "person.3.fill")
                    .font(.subheadline.weight(.semibold))
                    .foregroundStyle(.primary)
                    .padding(.horizontal, 16).padding(.vertical, 10)
                    .background(.regularMaterial, in: .capsule)
                    .padding(.top, 8)
                    .transition(reduceMotion ? .opacity : .move(edge: .top).combined(with: .opacity))
                    .accessibilityIdentifier("circleSwitchNotice")
            }
        }
        .task(id: switchNotice) {
            guard switchNotice != nil else { return }
            do { try await Task.sleep(for: .seconds(3)) } catch { return }
            withAnimation(reduceMotion ? nil : .easeInOut) { switchNotice = nil }
        }
        .overlay {
            if scenePhase != .active {
                theme.canvas.ignoresSafeArea()
                    .overlay(Image(systemName: "ticket.fill").font(.system(size: 56)).foregroundStyle(theme.accent))
                    .accessibilityLabel("TheaterLog privacy screen")
            }
        }
    }

    private var isPresentingModal: Bool {
        UIApplication.shared.connectedScenes.compactMap { ($0 as? UIWindowScene)?.keyWindow }
            .contains { $0.rootViewController?.presentedViewController != nil }
    }

    private func announceSwitch(to name: String) {
        let message = "Switched to \(name)"
        withAnimation(reduceMotion ? nil : .spring(duration: 0.4)) { switchNotice = message }
        AccessibilityNotification.Announcement(message).post()
    }

    private func openCircle() {
        settings = false
        selectedTab = 0
        model.openCircleRequest = UUID()
    }
}
