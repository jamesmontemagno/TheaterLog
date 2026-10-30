import SwiftUI
import SwiftData

@main
struct TheaterLogApp: App {
    @State private var model: AppModel?
    private let startupError: String?

    init() {
        do {
            #if DEBUG
            let isolated = ProcessInfo.processInfo.arguments.contains("-ui-testing")
            let demo = isolated ? ProcessInfo.processInfo.arguments.contains("-ui-testing-demo") : AppConfiguration.demoMode
            #else
            let isolated = false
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
                #endif
                _model = State(initialValue: AppModel(store: store, isolated: isolated))
            }
            startupError = nil
        } catch {
            _model = State(initialValue: nil)
            startupError = error.localizedDescription
        }
    }
    var body: some Scene {
        WindowGroup {
            if let model {
                RootView()
                    .environment(model)
                    .modelContainer(model.store.container)
                    .preferredColorScheme(.dark)
                    .tint(.cinemaGold)
                    .task { await model.start() }
            } else {
                ContentUnavailableView("Your diary is safe", systemImage: "externaldrive.badge.exclamationmark",
                    description: Text("The local store could not open. No data was reset. Restart the app or contact support.\n\(startupError ?? "")"))
                    .preferredColorScheme(.dark)
            }
        }
    }
}

struct RootView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.scenePhase) private var scenePhase
    var body: some View {
        @Bindable var model = model
        Group {
            if model.hasIdentity {
                TabView {
                    Tab("Circle", systemImage: "person.3.fill") { FeedView() }
                    Tab("Discover", systemImage: "magnifyingglass", role: .search) { SearchView() }
                    Tab("Log", systemImage: "plus.circle.fill") { SearchView(loggingMode: true) }
                    Tab("Diary", systemImage: "ticket.fill") { DiaryView() }
                }
                .tabBarMinimizeBehavior(.onScrollDown)
                .safeAreaInset(edge: .top, spacing: 0) {
                    if model.isDemo {
                        StatusStrip(text: "Demo mode · sample data · resets on launch", icon: "play.rectangle")
                            .accessibilityIdentifier("demoModeBanner")
                    } else if !model.isAuthenticated {
                        StatusStrip(text: "Credential revoked · diary kept on this device", icon: "lock.trianglebadge.exclamationmark")
                    } else if !model.isOnline {
                        StatusStrip(text: "Offline · saved changes will sync when connected", icon: "wifi.slash")
                    } else if !model.pending.isEmpty || model.sharedWishlist?.outbox.isEmpty == false {
                        let count = model.pending.count + (model.sharedWishlist?.outbox.count ?? 0)
                        let syncing = model.isSyncing || model.isWishlistSyncing
                        StatusStrip(text: "\(count) changes \(syncing ? "syncing" : "saved on device")",
                                    icon: syncing ? "arrow.triangle.2.circlepath" : "externaldrive")
                    }
                }
            } else { WelcomeView() }
        }
        .alert("TheaterLog", isPresented: Binding(get: { model.errorMessage != nil }, set: { if !$0 { model.errorMessage = nil } })) {
            Button("OK") { model.errorMessage = nil }
        } message: { Text(model.errorMessage ?? "") }
        .sheet(isPresented: Binding(get: { model.recoveryCode != nil }, set: { if !$0 { model.recoveryCode = nil } })) {
            RecoveryCodeView()
        }
        .onChange(of: scenePhase) { _, phase in
            if phase == .active { Task { await model.sync() } }
        }
        .overlay {
            if scenePhase != .active {
                Color.cinemaBlack.ignoresSafeArea()
                    .overlay(Image(systemName: "ticket.fill").font(.system(size: 56)).foregroundStyle(Color.cinemaGold))
                    .accessibilityLabel("TheaterLog privacy screen")
            }
        }
    }
}
