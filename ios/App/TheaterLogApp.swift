import SwiftUI
import SwiftData
import Sentry

@main
struct TheaterLogApp: App {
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
                #endif
                let appModel = AppModel(store: store, isolated: isolated)
                #if DEBUG
                if isolated && ProcessInfo.processInfo.arguments.contains("-ui-testing-recovery-code") {
                    appModel.recoveryCode = "ui-test-recovery-code-not-a-credential"
                }
                if isolated && ProcessInfo.processInfo.arguments.contains("-ui-testing-revoked") {
                    appModel.errorMessage = AppModel.revokedCredentialMessage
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
        }
        reportDemoError()
    }

    // Sentry demo: intentional handled error so the Sentry project has an event. Remove after the demo.
    private static func reportDemoError() {
        SentrySDK.capture(message: "Last sync timestamp is missing; using the launch time") { scope in
            scope.setLevel(.warning)
        }
        do {
            _ = try JSONDecoder().decode(Int.self, from: Data("\"never\"".utf8))
        } catch {
            SentrySDK.capture(error: error)
        }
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
                    .task { await model.start() }
            } else {
                ContentUnavailableView("Your diary is safe", systemImage: "externaldrive.badge.exclamationmark",
                    description: Text("The local store could not open. No data was reset. Restart the app or contact support.\n\(startupError ?? "")"))
                    .preferredColorScheme(theme.preferredColorScheme)
            }
        }
    }
}

struct RootView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.scenePhase) private var scenePhase
    @Environment(\.appTheme) private var theme
    @State private var settings = false
    @State private var selectedTab = 0
    var body: some View {
        @Bindable var model = model
        Group {
            if model.hasIdentity {
                TabView(selection: $selectedTab) {
                    Tab("Circle", systemImage: "person.3.fill", value: 0) {
                        FeedView(showSettings: $settings).theaterContentColors(theme: theme)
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
                    } else if model.isAuthenticated && (!model.pending.isEmpty || model.sharedWishlist?.outbox.isEmpty == false) {
                        let count = model.pending.count + (model.sharedWishlist?.outbox.count ?? 0)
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
            RecoveryCodeView().theaterContentColors(theme: theme)
        }
        .onChange(of: scenePhase) { _, phase in
            if phase == .active { Task { await model.sync() } }
        }
        .overlay {
            if scenePhase != .active {
                theme.canvas.ignoresSafeArea()
                    .overlay(Image(systemName: "ticket.fill").font(.system(size: 56)).foregroundStyle(theme.accent))
                    .accessibilityLabel("TheaterLog privacy screen")
            }
        }
    }
}
