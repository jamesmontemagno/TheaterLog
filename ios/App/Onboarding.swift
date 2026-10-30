import SwiftUI

struct WelcomeView: View {
    @Environment(AppModel.self) private var model
    @State private var recovering = false
    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 28) {
                    ZStack {
                        Circle().fill(Color.cinemaGold.opacity(0.14)).frame(width: 220, height: 220).blur(radius: 32)
                        Image(systemName: "ticket.fill")
                            .font(.system(size: 86)).rotationEffect(.degrees(-18)).foregroundStyle(Color.cinemaGold)
                    }.frame(maxWidth: .infinity).padding(.top, 35)
                    Text("Keep the\nbig-screen feeling.")
                        .font(.system(.largeTitle, design: .serif).weight(.bold))
                        .accessibilityIdentifier("welcomeTitle")
                    Text("Your cinema diary. Your people.\nLog the nights that stay with you, and see what your circle thinks.")
                        .font(.title3).foregroundStyle(.secondary)
                    VStack(spacing: 14) {
                        Button { Task { await model.authenticate() } } label: {
                            Label(model.isBusy ? "Creating your diary…" : "Start my diary", systemImage: "ticket")
                                .frame(maxWidth: .infinity).padding(.vertical, 8)
                        }
                        .buttonStyle(.glassProminent).disabled(model.isBusy).accessibilityIdentifier("createIdentity")
                        Button("I have a recovery code") { recovering = true }
                            .buttonStyle(.glass).disabled(model.isBusy)
                            .accessibilityIdentifier("recoverIdentity")
                    }
                    Text("No email, password, or tracking profile. Your recovery code is the only way back into your identity. Create or join a private circle after saving it.")
                        .font(.footnote).foregroundStyle(.secondary)
                    TMDBAttribution()
                }.padding(28)
            }
            .background(Color.cinemaBlack)
            .sheet(isPresented: $recovering) { RecoverIdentityView() }
        }
    }
}

struct RecoveryCodeView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var acknowledged = false
    @State private var revealed = false
    var body: some View {
        NavigationStack {
            VStack(alignment: .leading, spacing: 24) {
                Image(systemName: "key.horizontal.fill").font(.largeTitle).foregroundStyle(Color.cinemaGold)
                Text("Your one way back.").font(.largeTitle.bold())
                Text("Save this code in your password manager now. It is shown only once and is not stored in your diary, backups, or app settings. Recovery rotates your credentials and generates a new recovery code.")
                    .foregroundStyle(.secondary)
                if revealed {
                    Text(model.recoveryCode ?? "").font(.system(.title3, design: .monospaced))
                        .textSelection(.enabled).privacySensitive()
                        .frame(maxWidth: .infinity).padding().background(.quaternary, in: .rect(cornerRadius: 16))
                } else {
                    Button("Reveal recovery code", systemImage: "eye") { revealed = true }.buttonStyle(.glass)
                }
                Text("Keep it private. Anyone with this code can take over your identity. Avoid screenshots or shared clipboards.")
                    .font(.footnote).foregroundStyle(.secondary)
                Toggle("I saved my code somewhere safe", isOn: $acknowledged)
                Button("Continue to TheaterLog") {
                    model.recoveryCode = nil
                    dismiss()
                }.buttonStyle(.glassProminent).disabled(!acknowledged)
                Spacer()
            }
            .padding(24).navigationTitle("Save your recovery code").navigationBarTitleDisplayMode(.inline)
            .interactiveDismissDisabled()
        }
    }
}

struct RecoverIdentityView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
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
                    Text("Recovery replaces every local diary entry, pending change, group cache, and sync cursor with the recovered identity. Unsynced changes will be lost. Personal wishlists stay private and are kept separately for each identity on this device. The old recovery code stops working.")
                    if model.hasIdentity {
                        ShareLink("Export local diary first", item: model.diaryExport)
                    }
                    Toggle("I understand and saved any unsynced work", isOn: $confirmed)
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
            .navigationTitle("Recover identity")
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Cancel") { code = ""; dismiss() } } }
        }
    }
}

struct GroupSetupView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var joining = false
    @State private var name = ""
    @State private var code = ""
    @State private var displayName = ""
    var body: some View {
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
                    } else { TextField("Circle name", text: $name) }
                } footer: {
                    Text("You can belong to one circle at a time. Existing private visits stay private; only visits you choose to share are visible.")
                }
                Button(joining ? "Join circle" : "Create circle") {
                    Task {
                        if joining { await model.joinGroup(code: code.trimmed, displayName: displayName.trimmed) }
                        else { await model.createGroup(name: name.trimmed, displayName: displayName.trimmed) }
                        if model.group != nil { dismiss() }
                    }
                }
                .disabled(displayName.trimmed.isEmpty || (joining ? code.trimmed.isEmpty : name.trimmed.isEmpty) || model.isBusy || !model.isAuthenticated)
            }
            .navigationTitle(joining ? "Join your people" : "Make a circle")
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } } }
        }
    }
}

extension String {
    var trimmed: String { trimmingCharacters(in: .whitespacesAndNewlines) }
    var nilIfEmpty: String? { trimmed.isEmpty ? nil : trimmed }
}
