import SwiftUI
import TheaterLogCore
import UIKit

struct WelcomeView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    @State private var recovering = false
    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 28) {
                    ZStack {
                        Circle().fill(theme.accent.opacity(0.14)).frame(width: 220, height: 220).blur(radius: 32)
                        Image(systemName: "ticket.fill")
                            .font(.system(size: 86)).rotationEffect(.degrees(-18)).foregroundStyle(theme.accent)
                    }.frame(maxWidth: .infinity).padding(.top, 35)
                    Text("Keep the\nbig-screen feeling.")
                        .font(.system(.largeTitle, design: theme.isRetro ? .rounded : .serif).weight(.bold))
                        .accessibilityIdentifier("welcomeTitle")
                    Text("Your cinema diary. Your people.\nLog the nights that stay with you, and see what your circle thinks.")
                        .font(.title3).foregroundStyle(.secondary)
                    VStack(spacing: 14) {
                        Button { Task { await model.authenticate() } } label: {
                            Label(model.isBusy ? "Creating your diary…" : "Start my diary", systemImage: "ticket")
                                .frame(maxWidth: .infinity).padding(.vertical, 8)
                        }
                        .theaterPrimaryButton(theme: theme).disabled(model.isBusy).accessibilityIdentifier("createIdentity")
                        Button("I have a recovery code") { recovering = true }
                            .buttonStyle(.glass).disabled(model.isBusy)
                            .accessibilityIdentifier("recoverIdentity")
                    }
                    Text("No email, password, or tracking profile. Your recovery code is the only way back into your identity. Create or join a private circle after saving it.")
                        .font(.footnote).foregroundStyle(.secondary)
                    TMDBAttribution()
                }.padding(28)
            }
            .theaterBackground()
            .sheet(isPresented: $recovering) { RecoverIdentityView() }
        }
    }
}

struct RecoveryCodeView: View {
    @Environment(\.dismiss) private var dismiss
    @Environment(\.appTheme) private var theme
    @Environment(\.scenePhase) private var scenePhase
    let recovery: AppModel.RecoveryCode
    var requiresAcknowledgement = true
    @State private var acknowledged = false
    @State private var revealed = false
    @State private var copied = false
    @State private var saving = false
    @State private var saveOutcome: PasswordManagerSave.Outcome?
    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 24) {
                    Image(systemName: "key.horizontal.fill").font(.largeTitle).foregroundStyle(theme.accent)
                    Text("Your one way back.").font(.largeTitle.bold())
                    Text("Keep a copy of this code in your password manager so you can recover if you lose this device. Using the code replaces it with a new one.")
                        .foregroundStyle(.secondary)
                    if revealed {
                        HStack(spacing: 12) {
                            Text(recovery.code).font(.system(.title3, design: .monospaced))
                                .textSelection(.enabled).privacySensitive()
                                .frame(maxWidth: .infinity)
                            Button {
                                guard !recovery.code.isEmpty else { return }
                                UIPasteboard.general.setItems(
                                    [[UIPasteboard.typeAutomatic: recovery.code]],
                                    options: [.localOnly: true, .expirationDate: Date().addingTimeInterval(120)])
                                copied = true
                            } label: {
                                Image(systemName: "doc.on.doc").frame(minWidth: 44, minHeight: 44)
                            }
                            .buttonStyle(.glass)
                            .accessibilityLabel("Copy recovery code")
                            .accessibilityIdentifier("copyRecoveryCode")
                        }
                        .padding().background(.quaternary, in: .rect(cornerRadius: theme.radius(16)))
                        if PasswordManagerSave.isAvailable {
                            Button {
                                guard !saving else { return }
                                saving = true
                                Task {
                                    let outcome = await PasswordManagerSave.saveRecoveryCode(recovery.code, identityId: recovery.identityId)
                                    if outcome != .cancelled { saveOutcome = outcome }
                                    saving = false
                                }
                            } label: {
                                Label("Save to Passwords", systemImage: "key.viewfinder")
                                    .frame(maxWidth: .infinity, minHeight: 44)
                            }
                            .buttonStyle(.glass)
                            .disabled(saving)
                            .accessibilityHint("Opens your password manager to save the recovery code")
                            .accessibilityIdentifier("saveRecoveryCodeToPasswords")
                            if let saveOutcome {
                                Text(saveOutcome == .failed
                                     ? "Your password manager couldn’t save the code. Copy it and save it manually."
                                     : saveOutcome == .isolated
                                     ? "Password manager saving is disabled during UI tests."
                                     : "If you saved it, find it under TheaterLog recovery code and your identity ID.")
                                    .font(.footnote).foregroundStyle(.secondary)
                                    .accessibilityIdentifier("recoveryCodeSaveResult")
                            }
                        }
                        if copied {
                            Text("Recovery code copied. The clipboard copy expires in 2 minutes.")
                                .font(.footnote).foregroundStyle(.secondary)
                                .accessibilityIdentifier("recoveryCodeCopied")
                        }
                    } else {
                        Button("Reveal recovery code", systemImage: "eye") { revealed = true }
                            .buttonStyle(.glass).accessibilityIdentifier("revealRecoveryCode")
                    }
                    Text("Keep it private. Anyone with this code can take over your identity. Avoid screenshots or shared clipboards.")
                        .font(.footnote).foregroundStyle(.secondary)
                    if requiresAcknowledgement {
                        Toggle("I saved my code somewhere safe", isOn: $acknowledged)
                        Button("Continue to TheaterLog") { dismiss() }
                            .theaterPrimaryButton(theme: theme).disabled(!acknowledged)
                    }
                }
                .padding(24)
            }
            .theaterFormBackground(theme: theme)
            .navigationTitle(requiresAcknowledgement ? "Save your recovery code" : "Recovery code")
            .navigationBarTitleDisplayMode(.inline)
            .interactiveDismissDisabled(requiresAcknowledgement)
            .toolbar {
                if !requiresAcknowledgement {
                    ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } }
                }
            }
            .onChange(of: scenePhase) { _, phase in
                if phase == .background { revealed = false }
            }
        }
    }
}

struct RecoverIdentityView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.appTheme) private var theme
    @State private var code = ""
    @State private var confirmed = false
    var body: some View {
        NavigationStack {
            Form {
                Section("Recovery code") {
                    SecureField("Paste your recovery code", text: $code)
                        .textInputAutocapitalization(.never).autocorrectionDisabled()
                        .accessibilityIdentifier("recoveryCodeInput")
                }
                Section {
                    if model.pendingCount > 0 {
                        Label("\(model.pendingCount) pending changes across your diary and circles will be lost.",
                              systemImage: "exclamationmark.triangle")
                    }
                    Text("Recovery replaces every local diary entry, pending change, group cache, and sync cursor with the recovered identity. Unsynced changes will be lost. Personal wishlists stay private and are kept separately for each identity on this device.")
                    Text("Importing this recovery code deactivates the previous device credential for this identity. Other devices using it will no longer be able to sync until recovered again. The code you import will stop working immediately and will be replaced by a new recovery code. Save the new code before continuing.")
                        .accessibilityIdentifier("recoveryCredentialWarning")
                    if model.hasIdentity {
                        ShareLink("Export local diary first", item: model.diaryExport)
                    }
                    Toggle("I understand the old code and device credential will stop working, and saved any unsynced work", isOn: $confirmed)
                        .accessibilityIdentifier("recoveryConsent")
                }
                Button(model.isBusy ? "Recovering…" : "Recover identity") {
                    let savedCode = code.trimmingCharacters(in: .whitespacesAndNewlines)
                    code = ""
                    dismiss()
                    Task { await model.authenticate(recovery: savedCode) }
                }
                .disabled(!confirmed || code.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty || model.isBusy)
                .accessibilityIdentifier("submitRecovery")
            }
            .scrollContentBackground(theme.isRetro ? .hidden : .automatic)
            .theaterFormBackground(theme: theme)
            .keyboardDismissible()
            .navigationTitle("Recover identity")
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Cancel") { code = ""; dismiss() } } }
        }
    }
}

struct GroupSetupView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.appTheme) private var theme
    @State private var joining = false
    @State private var name = ""
    @State private var code = ""
    @State private var displayName = ""
    @State private var finishing = false
    @State private var joined = false
    @State private var setupError: String?
    @State private var pushIntro: PushIntroMode?

    init(inviteCode: String? = nil) {
        _joining = State(initialValue: inviteCode != nil)
        _code = State(initialValue: inviteCode ?? "")
    }

    var body: some View {
        if let pushIntro {
            CircleNotificationIntro(mode: pushIntro)
        } else {
            setupForm
        }
    }

    private var setupForm: some View {
        NavigationStack {
            Form {
                Section {
                    Picker("Circle", selection: $joining) {
                        Text("Create").tag(false)
                        Text("Join").tag(true)
                    }.pickerStyle(.segmented)
                    TextField("Your display name", text: $displayName).textContentType(.nickname)
                    if joining {
                        TextField("Invite code", text: $code).textInputAutocapitalization(.never).autocorrectionDisabled()
                            .accessibilityIdentifier("circleInviteCode")
                    } else { TextField("Circle name", text: $name) }
                } footer: {
                    Text("Your display name is for this circle only. This becomes your active circle for new shares. Existing visits won’t move.")
                }
                Button(joining ? "Join circle" : "Create circle") {
                    Task {
                        guard !finishing else { return }
                        finishing = true
                        setupError = nil
                        defer { finishing = false }
                        if joining { joined = await model.joinGroup(code: code.trimmed, displayName: displayName.trimmed) }
                        else { joined = await model.createGroup(name: name.trimmed, displayName: displayName.trimmed) }
                        if !joined, model.isAuthenticated {
                            setupError = model.errorMessage ?? "Couldn’t add another circle. Check your circles and try again."
                            model.errorMessage = nil
                        }
                    }
                }
                .disabled(displayName.trimmed.isEmpty || (joining ? code.trimmed.isEmpty : name.trimmed.isEmpty) ||
                    finishing || joined || model.isBusy || !model.isAuthenticated || !model.directory.canAdd)
                if joined { LoadingStatus("Checking circle notifications…", systemImage: "bell") }
                if let setupError { Text(setupError).foregroundStyle(.red) }
            }
            .scrollContentBackground(theme.isRetro ? .hidden : .automatic)
            .theaterFormBackground(theme: theme)
            .keyboardDismissible()
            .navigationTitle(joining ? "Join your people" : "Make a circle")
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button(joined ? "Done" : "Cancel") { dismiss() } } }
            .task(id: joined) {
                guard joined else { return }
                let mode = await model.pushIntroMode()
                guard !Task.isCancelled else { return }
                if let mode { pushIntro = mode } else { dismiss() }
            }
        }
    }
}

extension String {
    var trimmed: String { trimmingCharacters(in: .whitespacesAndNewlines) }
    var nilIfEmpty: String? { trimmed.isEmpty ? nil : trimmed }
}
