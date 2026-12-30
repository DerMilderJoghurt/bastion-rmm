# Changelog

All notable changes to Bastion RMM. Format based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), versions follow [SemVer](https://semver.org/).
Deutsche Fassung: [CHANGELOG.md](CHANGELOG.md)

## [0.117.0] - 2026-12-30

Agent version: 0.108.0 (unchanged).

### Added
- **Type your own script:** the “Run script” window now offers “Type your own” next to “From the library”. Type or paste a script, or drop a file, and run it right away. You can choose PowerShell 5.1 and 7 (32 and 64-bit), CMD and Bash, depending on the operating system. Bastion recognizes the language when you paste.
- **Script on several devices:** select devices in the device list and choose “Run”, “Run script”. This works with scripts from the library and with ones you type in. Before the start you see where it runs. Devices that are offline or do not fit are skipped, with the reason. Afterwards the window shows status and output per device.
- **Runs on several devices** can be found again later in the library and in the window under “Earlier runs”.
- **Save to library:** a script you typed in can be added to the library before or after it runs.

### Permissions and interfaces
- Only people who may run scripts on the device and also use its shell can type in their own. Every run is in the activity feed; the text is only visible to people who could type one in themselves.
- API and MCP: new are `run_library_script_on_devices`, `list_script_batches` and `get_script_batch`. Custom scripts still only run there through `run_script` in the MCP server.

## [0.116.1] - 2026-12-30

Agent version: 0.108.0 (unchanged).

### Fixed
- **AI chat, number in the sidebar:** if you are on another page while the AI is answering, the number and the message now appear a few seconds after the answer. Before, it took up to half a minute, and every page change started over.
- **AI chat, open chat:** if you can already see the answer, the number disappears by itself, without a click in the list. “The AI's answer is ready” no longer appears then either.
- **AI chat at the side:** while it is closed, a new answer counts as unread and is announced.
- **AI chat on two devices:** when you return to an open chat that you continued elsewhere, it loads the new messages.

## [0.116.0] - 2026-12-30

Agent version: 0.108.0 (unchanged).

To use everything, reconnect each Microsoft 365 once (menu “…” → “Reconnect”). Making changes is off by default, you switch it on per Microsoft 365 with “Manage”. At first only “Full access” has the new permissions.

### Added
- **Microsoft 365 in the sidebar:** one page compares all customers. Click a number to open what is behind it. “Add customers” connects an existing or a new customer.
- **Manage Microsoft 365:** block users, sign them out everywhere, reset password and multifactor, change licences and groups, also for several users at once. For mailboxes: automatic replies, forwarding, access and converting to a shared mailbox. Sync, lock and reset devices through Intune. Bastion does not change accounts with an admin role.
- **Employee leaves:** block the account, convert and hand over the mailbox, forwarding, automatic reply, licences and groups in one go. If the account comes from Active Directory, Bastion handles both sides together.
- **New employee:** create an account with licences and groups, from a template if you like.
- **Account hacked:** one button blocks the account, resets password and multifactor, signs out everywhere and turns off suspicious rules and forwarding. You also see recent sign-ins* and apps with access.
- **Suspicious inbox rules** raise an alarm, for example when a rule forwards invoices externally and hides them.
- **Target state:** 12 settings that should be right in every Microsoft 365, with an explanation and where to find them at Microsoft. Turn off what should not count for a customer.
- **Emergency admin:** mark the account that normally nobody uses. If someone signs in with it*, you get an alarm.
- **Defender:** Microsoft Defender alerts with an alarm. **Audit log:** who changed what at Microsoft.
- **Email not delivered?** Message tracing shows what happened to an email and explains the reason.
- **Clean up:** accounts unused for a long time*, invitations never accepted and groups without members or owners.
- **Mailbox backup:** which mailboxes “Microsoft 365 Backup” protects and whether another backup product is connected.
- **Users and devices belong together:** a device shows its Microsoft 365 account, a user shows their devices and their Active Directory account. The list tells whether an account comes from Active Directory or exists only in the cloud.
- **BitLocker keys from Entra** appear on the device if you want. Bastion does not store them and logs every retrieval.
- **Workflows** now also start on Microsoft 365 alarms.
- **Edit AI providers:** a pencil in the list opens models, key and prices.
- **API and MCP** can do the same. They never return passwords or BitLocker keys.
- \* This needs Entra ID P1 at the customer.

### Changed
- Mailboxes, OneDrive and SharePoint show names instead of placeholders. Bastion changes this when connecting if you want, Microsoft takes up to two days.
- Microsoft outages no longer raise an alarm. Only open ones are shown at first, “Include resolved” shows the rest.

## [0.115.0] - 2026-12-30

Agent version: 0.108.0 (unchanged).

At first only “Full access” has the new permissions: view, re-read, connect and disconnect Microsoft 365.

### Added
- **Microsoft 365 per customer:** customers have a new “Microsoft 365” tab. Click “Connect”, a Global Administrator of the customer signs in once, and Bastion sets up the rest. A customer can have several Microsoft 365 tenants, each with its own name and its own checks. Bastion only reads, and never the contents of emails and files.
  - Users: active, blocked, guests, groups, admin roles and last sign-in*.
  - Security: secure score with recommendations, users without multifactor*, risky sign-ins* and conditional access policies*.
  - Licences: bought, assigned, free, subscription terms and what is being paid for blocked accounts. An old subscription that a new one has taken over is shown as “Replaced” and raises no alarm.
  - Mailboxes: size, how full they are, shared mailboxes and external forwarding.
  - Storage and Teams: SharePoint, OneDrive, teams without an owner and the default for external sharing.
  - Devices from Entra and Intune*, linked to the devices in Bastion, so you can see which PC is missing the agent.
  - Apps: who has access to what and when keys expire.
  - Microsoft service issues and planned changes.
  - Domains with SPF, DKIM and DMARC, each explained.
  - \* This needs an extra Microsoft licence at the customer (Entra ID P1 or P2, Intune). If it is missing, that place says so and everything else still works.
- **17 new checks for Microsoft 365** with alarms and notifications, for example new global admin, administrator without multifactor, external forwarding, mailbox almost full, expiring app keys and Microsoft service issues. Bastion creates eleven of them when connecting.
- **API and MCP** read and manage the connections too. The demo shows three examples.

## [0.114.0] - 2026-12-30

Agent version: 0.108.0 (unchanged). It goes with Bastion Connect 1.24.1, which updates by itself.

At first only "Full access" has the new permissions: archive devices, replace a device with a new one, write down solutions to alarms.

### New
- **Reported problems straight to your phone:** When a user reports a problem in the agent window, it can also go out by Telegram, email or any other channel, with name, device and text. The notifications have a new event "User reports a problem" for it. It is sent on its own and also during maintenance.
- **VMs without backup:** The "Backups" page has a "VMs" tab. It shows which VM is in no backup job, which one suddenly stopped being backed up, and what backs up the others. You can get a notification as well, also when it works again.
  - Proxmox VE: Bastion reads the jobs with their VMs and containers, so the result is certain.
  - Hyper-V and VMware: Bastion can tell when a backup program names the VM in its runs or when the VM backs itself up. If that is not enough, it says "unknown" instead of raising a warning.
  - If a VM needs no backup, enter the reason and it stays quiet.
- **"What happened just before?" next to the alarm:** Updates, installed and removed programs, restarts, lost connections, jobs, other alarms and changes from the hours before are shown right beside it. The period goes from 6 hours to 7 days.
- **Remember the solution:** When you finish an alarm, write down what helped. The next time the same alarm comes up, the note is there, also when the same check triggers on another device. This works for checks, jobs and devices without contact.
- **Replace a device:** A new PC takes over tags, custom fields, notes, contact, links, assignments, exceptions, jobs, its own checks and programs from the old one. You see beforehand what comes along and untick what does not fit. It is in the menu of the new device under "Change device".
- **Tidy up old devices:** The page "Old devices" (device list) shows what has not reported for a long time. Archived devices disappear from lists, alarms and jobs, but stay stored with their history and keys and can be brought back. If one reports again, it returns by itself. You can also delete them there, after a confirmation.

### Fixed
- **Agent icon:** The menu lacked the areas "Overview", "Actions" and "Kiosk".

## [0.113.0] - 2026-12-30

Agent version: 0.108.0 (new). It is required for end-to-end encryption, recording and locking input in remote control, the second address and a new certificate of the server, the “Overview” in the agent window, return values from variables and special characters in output. Everything else keeps working with all agents from 0.78.0. It comes with Bastion Connect 1.24.0.

At first only “Full access” has the new permissions. Actions such as isolating, cleaning up or renaming each need their own. AI chat, “Forgot password” and single sign-on are off by default.

### Added
- **Remote control, end-to-end encrypted:** The server cannot read the screen, clipboard or input. Browser and device show the same security code.
- **Remote control, lock input:** Mouse and keyboard on the device do not respond while you work (Windows and Linux). Ctrl+Alt+Del lifts the lock, and it ends by itself after a disconnect.
- **Remote control, screenshot and recording:** Both are stored only on your computer. The device shows when it is being recorded.
- **Single sign-on:** Sign in via Microsoft Entra ID, Google, Authentik, Keycloak, Authelia, Okta, any other OpenID provider, GitHub, SAML 2.0, LDAP or Active Directory. If you wish, the account is created at first sign-in and the role comes from the group.
- **Single sign-on only:** Once it has worked, you can block sign-in with a password. An emergency account remains, plus the emergency exit `BASTION_PASSWORD_LOGIN=on`.
- **Forgot password:** Link by email, valid for a short time and only once. One switch for everyone.
- **AI chat** with the provider and model of your choice: Claude, OpenAI, many other providers and your own models via Ollama or LM Studio. The AI may only do what you may do. It shows every change as a plan, and only your approval carries it out. If you do not want that, switch on “Changes without asking” (off by default).
  - The answer keeps running when you change pages. A message and the number in the menu show that it is ready. If you like, the chat stays at the side.
  - My chats and public chats, search in both and via Ctrl+K, pinning, recycle bin with a time limit.
  - Attach images, PDFs and text files. “Ask AI” is available on devices, alerts, checks and jobs.
  - Templates, standing instructions, notes per customer and scheduled questions that may only read.
  - Edit a question, get a new answer, have a change undone, tables as CSV or chart, use an answer as a note, script or AI command.
  - Usage and cost per user with a monthly limit, internet search (off by default) and sending customer data only as placeholders.
- **Logins for SSH and RDP** per customer, site or device. They are inherited downwards, the IP address comes from the inventory, and “Applies to” separates devices in the domain from those without. When connecting you choose one and are signed in, SSH also works right in the browser.
  - Test, replace the password centrally, expiry date with a reminder, confirmation before connecting and an overview of all logins.
  - Bastion stores passwords and keys encrypted and never shows them again.
- **Server certificate** (Settings → System): upload your own or get one from Let's Encrypt, via the web server or DNS. Bastion checks it, switches without a restart, renews it by itself and can go back. The page shows beforehand which devices would lose the connection.
- **Agent window, overview:** status light for backup, antivirus, updates and free space, notes and links from IT, “Report a problem” with a screenshot, planning a restart yourself and “Do not disturb”. Each part can be switched off. If you already have your own rules, switch the section on under “Agent interface”.
  - Messages marked “Urgent” appear despite “Do not disturb”.
- **Software packages:** several programs under one name, for example “Standard software”, also from different sources. You choose them in configurations, assignments, jobs and workflows like a single program.
- **Email via Microsoft 365** without registering an app yourself: click “Connect” and sign in as an administrator, Bastion sets up the rest. Also a sender name, your own texts with placeholders, a test mail with detailed troubleshooting and the commands that restrict the app to one mailbox.
- **Scripts, return values from variables:** `$knr = "12345"` is enough. “Test on device” then shows all variables, and one click puts one into a custom field.
- **Scripts:** a separate use “Workflow”, self-healing with monitoring scripts too, a new exchange identifier on request and saving a script as an AI command.
- **Shell:** screenshot and recording as in remote control, the history also as a text file on request.
- **Baselines:** The target state of your devices via assignments, each one off, report only or enforce. The “Baselines” page shows deviations per customer. If a baseline is removed, Bastion restores the old value.
  - Windows settings, browsers, services, printers, network drives, Wi-Fi, certificates, unwanted programs, Microsoft Defender, Windows Firewall, BitLocker and distributed files.
  - Assignments can have an end date (“Valid until”).
- **Jobs:** An assistant asks what should happen and shows beforehand which devices are affected.
  - New: install software from all package sources, distribute files (if you wish, one device at the site passes them on), clean up, repair Windows, restore point, rename with domain join, and isolate.
  - Waves: first the test devices, then a part, then the rest. The job stops if there are too many errors.
  - Skip holidays, take a safeguard first (restore point or snapshot) and compare the results of all devices in one table.
  - Exit code 2 counts as a warning, with its own alert. The “Output” column shows the first line, a click shows everything.
- **Workflows:** The new actions are also available as steps, for example isolating a device. It stays reachable for Bastion, and the isolation ends by itself.
  - New triggers: an email, and several events together. The content of the email is never a command.
  - AI step: summarizes an error and suggests a solution, but may not carry anything out.
  - Approval via Telegram for linked users, valid once and with an expiry.
  - Templates that let devices repair themselves.
- **Flathub and Snap in patching**, with configurations, exceptions, kiosk and history, and in jobs and workflows. The search runs via a device. If Flathub is missing on the device, the agent sets it up.
- **Package search with tabs** per source in workflows, jobs and assignments. Bastion remembers results for six hours.
- **Second server address** (Settings → System → “Server address”): If the main address cannot be reached, the agents use the other one. To move, you swap the two, and the devices follow without reinstalling. A list shows which ones are still missing.
- **Tamper-evident log:** Every entry in the activity feed is chained to the previous one. If someone changes or deletes something in the database, Bastion shows the place and warns you.
- **Community:** Recommended and checked entries, risks, packages and announcements.
  - Everyone can create categories and systems when sharing, for all types of entries. Everyone then sees them. A category is no longer mandatory.
  - Tags are shown as labels, and existing ones are suggested.
  - If you wish, Bastion fetches the list every few minutes, every five at the earliest.
  - You read and write replies to your requests and bugs directly in Bastion. Every change of status is shown, the number in the menu shows what is new.
  - Withdrawn and rejected entries can be deleted from “Shared from here”.
- **Baselines, jobs on the device:** The “Baselines” page explains itself. The “Jobs” tab of a device leaves out empty sections, and you can delete the history (separate permission).
- **Suggested tags:** Wherever you enter a tag, you can choose from the existing ones, including those created in the settings.

### Changed
- “Settings” is back under “Administration” in the menu.
- CMD jobs that end with exit code 2 are now a warning and no longer an error.
- Settings → “Server address” shows the address from `BASTION_PUBLIC_URL`. What you change there takes precedence and stays saved.
- “Share” and “Report a request or bug” say what is still missing instead of only showing a grey button.
- When you add a tag to a device, the page stays where it is. This also applies to other forms.

### Fixed
- Special characters such as umlauts in the output of scripts and commands arrived incorrectly on Windows.
- Proxmox Backup Server: if guests from two datastores have the same name, Bastion mixed up their runs and showed a good backup as failed.
- The search field in the “Run script” window was too high.
- Settings → Notifications → Channels: The page reported “Saved.” but saved nothing.
- Selection lists in windows were cut off at the bottom, for example in “New tag”.
- A saved password in the inputs of a script was lost when editing.
- Around 250 texts were still German in the English interface.

## [0.112.0] - 2026-12-29

Agent version: 0.106.0 (unchanged).

Without a rule, Bastion sends no alarms. Create the first one under Settings → Notifications. At first only “Full access” has the new permissions (rules, history, open messages).

### Added
- **Notifications for alarms:** rules decide who learns what through which channel.
  - For each rule you choose events, checks, customers, type, system (Windows, Mac, Linux server, Linux client) and tags of the devices and the level it starts at. Without a selection it applies to everything. For the check “Script” you can pick single scripts.
  - Besides checks, Bastion reports: device offline, site unreachable, backup failed, job or update failed, certificate about to expire, new critical vulnerability and new device.
  - “Send nothing” leaves something out: rules below no longer get it. Change the order with the arrows.
  - The recipient is the one from the channel, a separate one per rule or the customer's main contact. Once everything is fine again, an all-clear follows.
- **New channels:** Microsoft 365 (Graph with OAuth, without SMTP) and Apprise with your own server. Email (SMTP), Telegram and webhook are still there.
- **Fallback channel:** if a channel fails twice in a row, Bastion uses another one.
- **Quiet hours:** at night and on whole days only critical messages, the rest follows together afterwards. Off by default.
- **Fewer messages:** three or more reports in quick succession become one message. If a whole site goes down, Bastion reports the site instead of every device. During maintenance it stays quiet.
- **Reminder** while a critical alarm is open and nobody has taken it, every four hours by default.
- **History and Open:** what was sent, what is waiting and what failed, with the wording. You can send open messages again or discard them.
- **Community, categories:** scripts have a category you can filter by. When sharing you pick it from a fixed list, Bastion suggests a suitable one and asks if the choice does not fit. The categories of your own library stay as they are.

### Changed
- **Workflows:** the star for favourites is at the front of the row.
- **Community:** Bastion can fetch the list every hour, every two hours or at your own interval. “Withdraw” also deletes the issue on GitHub if the account is allowed to.

### Security
- The token of the Telegram bot and the addresses of webhooks were written to the server log. This is fixed. If you passed on server logs, create a new token with BotFather.

## [0.111.0] - 2026-12-29

Agent version: 0.106.0 (new). It is needed for scripts from the library, checks from SNMP templates and conditions on files, folders and the registry. Everything else keeps working with all agents from 0.78.0. Bastion Connect 1.22.0 adds the workflow buttons to the agent window.

At first only “Full access” has the new permissions. Give them to other roles under Settings → Roles.

### Added
- **Script library:** its own page in the menu on the left, with categories, versions and comparison.
  - Just drag files in. Bastion recognizes PowerShell, Command Prompt and Bash and reads the inputs.
  - PowerShell 5.1 or 7, each in 32 or 64 bit. If the chosen version is missing on the device, nothing else starts, and Bastion tells you what to do.
  - Inputs with their own form, results with their own view (table, bars, heat map and more). Results can fill custom fields. Passwords never appear in plain text.
  - A script runs directly on the device, as a job, as a check or as self-healing when a check reports an error.
  - Scripts from GitHub repositories and single addresses. Imported scripts stay locked until you release them, and Bastion never takes over new versions by itself.
- **Workflows:** when something happens, Bastion does the next steps, for example “New device is a domain controller, then tag DC”.
  - Triggers such as schedule, new device, offline, alarm, job, tag, sign-in, network discovery or a web address. Plus conditions, branches, waiting, repeating and approvals.
  - Test run without consequences, a look back over 30 days, history per step, evaluation with time saved, templates, building blocks and variables per customer.
  - A workflow may only do what you may do. You confirm steps that disturb a device or delete something when creating them, and they can be limited to the maintenance window. The emergency stop halts all of them.
  - You can give single workflows to users as a button in the agent window. This is off by default.
- **Community:** its own page in the menu on the left, with one search across everything others have shared: scripts, workflows, assignments, jobs, check packages, SNMP templates, AI commands, templates for OPNsense and MikroTik, patch policies, custom fields, filter templates, message texts, translations and more.
  - Searching and importing works without an account. To share, connect a GitHub account once under Settings → Community. If you like, users may use their own.
  - Before sharing you see everything that goes out. Bastion removes customers, devices, web addresses and passwords, and if it still finds a password or key, nothing goes out.
  - Imported entries are switched off and have no target. Bastion shows new versions with a comparison, never takes them over by itself, and you can go back to the previous one.
  - Ratings, “Report a request or bug”, export and import as a file, and a private collection from your own GitHub repository.
- **SNMP templates** in the library: your own values and tables by OID, with limits, formulas and plain text. The “SNMP template” check uses them.
- **25 new conditions** for assignments and workflows, for example Windows version, free space, IP range, open port, uptime, age of the backup, file or registry value present, and your own script. The editor shows them in groups with a search. If Bastion does not know a value, the condition does not match.
- **Delete chats**, one or several, including pictures and files, also in the agent window. There is a separate permission for it.
- **Templates for messages** to users.
- **Default filter template:** the star on a template always loads it on that page.
- **Jobs as favorites**.

### Changed
- **Tables** show their full length by default. Anyone who chose “Up to the edge of the screen” keeps it. You can change it in your profile.
- **Installing the agent:** the customer’s main site is already selected.
- **Bastion Connect in the profile:** “Choose a device” can be filtered by customer.

### Fixed
- Linux servers were listed under “Choose a device” in the profile although servers are excluded.

## [0.110.0] - 2026-12-28

Agent version: 0.105.0 (new, only required for messages from a Firebox). Everything else keeps working with every agent from 0.78.0.

### Added
- **Check “WatchGuard”** shows more:
  - **Throughput:** sent and received, with history and your own limits.
  - **Policies:** amount of data, open connections and dropped packets, the busiest ones first.
  - **VPN tunnels:** throughput and errors per peer, plus the history of all tunnels together.
  - **DHCP:** leased addresses and how full the range is. Warns before no address is left.
  - **PPPoE:** state, address and duration. Reports a lost connection.
- **Messages from the Firebox (SNMP traps):** Bastion accepts what the Firebox reports on its own, for example a blocked attack. You choose from which level the check warns and how long the message stays. This is off by default.
  - The receiver is the device with the agent that also measures, on UDP port 162. Nothing changes in Docker or on the reverse proxy.
  - On the Firebox you enter it under System, SNMP as SNMP Management Station and enable “Send SNMP Trap” on the policies.
- **WatchGuard sensor separate from the server:** New values and limits now arrive as a sensor update under Settings → “Sensors & checks”, without a new version of Bastion and without a restart. Whether it takes effect on its own or only after you release it is set there, as with the other sensors, and you can withdraw it.

### Fixed
- On phones the name and the buttons in the window of a check no longer overlap.

## [0.109.0] - 2026-12-28

Agent version: 0.104.0 (unchanged). The new check works with every agent from 0.78.0.

### Added
- **Check “WatchGuard”** shows what matters most on a Firebox, using SNMP:
  - **System:** Fireware version, uptime, CPU, memory and connections, with limits and history. Reports every restart if you want.
  - **License and signatures:** warns before a license expires and when Gateway AntiVirus or Intrusion Prevention have not been updated for too long.
  - **VPN tunnels:** peer, start and amount of data. Bastion remembers peers that were connected for a full day and reports when one is missing. You can also name them yourself.
  - **FireCluster:** role and health of both members. Reports a failover, a missing member and disconnected ports.
- **Works without a network device too:** The check runs on any device with an agent that reaches the Firebox. The address and the SNMP access (v1, v2c or v3) are then part of the check, community and passwords encrypted. For a network device the address stays empty.
- **Template “WatchGuard Firebox”** for a check package with interfaces, internet and firmware.
- **Check “VPN tunnels”** also reads the tunnels of a Firebox.
- **Check “Firmware”** recognizes Fireware and lists known vulnerabilities, also for older models with their own updates.

### Fixed
- **Uptime and restart** now count from the start of the device where it reports both. Previously every restart of the SNMP service counted as a restart of the device.
- On phones the buttons at the bottom of dialogs stay fully visible, they now wrap onto a second line.

## [0.108.0] - 2026-12-28

Agent version: 0.104.0 (new, required for the question on the device, “This is my computer” and domain controllers), Bastion Connect: 1.21.0 (new, for “Add this computer”). Devices with older agents stay managed as before.

### Added
- **Your own computers in your profile:** Profile → “Bastion Connect” shows your computers. Previously a computer was only added with the first VPN.
  - “Add this computer” adds the computer you are sitting at, with the agent or with Bastion Connect only.
  - “Choose a device” asks another device with an agent. A window appears there, and only after “Allow” does it belong to you. This has its own permission, after the update only full access has it.
  - Bastion Connect from your own profile adds the computer by itself after the installation. For this, the download is valid for one hour and for one computer.
  - “Install agent” has the switch “This is my computer”, off by default. The token is then always valid for one hour and for one computer. The account that is signed in at the screen afterwards is assigned.
- **Automatic backup of Bastion** (Settings, Maintenance, Backups), off by default:
  - Schedule with fixed times, every x hours or custom.
  - Up to two storage locations: local folder, S3, SMB, NFS, SFTP, FTPS or WebDAV. Bastion reads every backup back completely once and only then reports success.
  - “Back up now” also stores the backup at the storage locations if you like.
  - “Delete old backups” keeps the last x automatic backups. Backups made by hand and before updates stay. Off by default.
  - Alarm when a backup fails or the last good one is too old. Off by default.
  - Restoring works directly from the storage location, also with a fresh installation.
  - The emergency sheet names the storage locations. A separate permission, API and MCP are included. Bastion never hands out passwords or keys.
- **Creating customers:** the window now also asks for customer number, match code, contact, address and notes. Afterwards the sites can be created one after the other, the first one already has the address of the customer.
- **Console** is now also available in the window of a VM with Hyper-V, as with Proxmox.

### Changed
- **Windows updates on the device:** hover over the state (for example “Windows automatic updates blocked”) and Bastion explains what it means and what to do.
- Storage locations for your own packages and for backups are set up in the same window. If a storage location is full, the advice in the message now fits both.

### Fixed
- **Remote control, “Each monitor in its own window”** often opened only one monitor, because the browser allows only one new window per click. Bastion now notices this, shows which monitors are missing, opens them one by one and explains how to allow pop-ups for Bastion. After that, one click opens all of them, in Chrome and Edge each on its own screen.
- **Editing printers:** The window opens immediately with the details from the inventory, which used to take several seconds. Bastion then reads drivers and port from the device and shows this at the bottom of the window, an agent from 0.104.0 answers much faster. Whatever you type in the meantime stays. Cron jobs, default programs and the backups of shares now open the same way.
- **Domain controllers:** reading Active Directory failed with Windows PowerShell 5.1 when a list was empty (agent 0.104.0 or later).
- On Windows, the agent checks every five minutes instead of every hour whether it has to take over the links of Bastion, for example after Bastion Connect was uninstalled. On a Mac, a leftover settings file of Bastion Connect no longer gets in the way (agent 0.104.0 or later).
- On a phone, fields in windows are placed below each other instead of being cut off in narrow columns. During the initial setup, the version line no longer covers any buttons.

## [0.107.1] - 2026-12-28

Agent version: 0.103.4 (new, required for the full time to save before a restart and for the notes on the scan on restart), Bastion Connect: 1.20.1 (new, for the language of the buttons). Devices with older agents stay managed as before.

### Fixed
- **Restart without “Force programs to close” while the screen is unlocked:** users now get the full five minutes to save. Windows gives up after one minute and locks the screen, from then on the agent asks again every 30 seconds (agent 0.103.4 or later). No second “Save?” window opens while the first one is still open.
- **Windows Defender scan on restart:**
  - Microsoft does not offer it for Windows Server and devices with an ARM processor. There, the menu item is now locked and states the reason, API and MCP refuse as well.
  - If the Windows Recovery Environment is switched off, the agent says so beforehand and names the command to switch it on (agent 0.103.4 or later). Previously the scan failed without an explanation.
  - Shortly after startup, the agent also tries again after other errors. If the message lacks the error code, it takes the code from the Defender log.
- **Text and buttons in the same language:** below a German chat notice or message on the device, the buttons read “Reply” and “Later” if the agent window was set to English or Windows, macOS or Linux runs in English. The buttons now follow the language of the text. Switching between light and dark in the agent window no longer fixes the language as well.
- If a program holds up a restart from a job and someone restarts the device by hand shortly after, the job no longer shows “Successful” but “Warning” (from agent 0.103.4). A job that shuts a device down is finished as soon as the device has signed off. Until now it sometimes stayed on “Running” and later failed with “No response”.
- **Newly installed devices** appear in Bastion immediately, online and with their operating system. Previously they waited for the first complete inventory and showed as “Offline” until then, sometimes for several minutes (agent 0.103.4 or later). Later on, a device also stays online while an inventory takes longer.
- The icon next to the clock now appears right after the installation: Bastion Connect is downloaded before PowerShell 7 and ffmpeg. The first vulnerability scan waits for the first inventory.
- In the kiosk, messages about failed installations now also appear in English when the agent window is set to English.
- If a device disconnects in the middle of an action, for example during a restart or an agent update, Bastion now says so. Previously it said “Please update the agent”, and the error log pointed to a full disk. Installations and sequences across several servers then continue instead of counting as failed.
- **URL in the agent's network:** the web interface of the WatchGuard Firebox appeared without styling, reported that JavaScript was missing and did not allow signing in. The tunnel now copes with devices that
  - send their own CORS headers (the cause with WatchGuard),
  - reject requests without a referer, including the sign-in,
  - write checksums into the page without quotation marks,
  - send pages as XHTML or without a content type, or redirect with the “Refresh” header,
  - have umlauts or percent signs in file names,
  - accept only a few connections at a time (agent 0.103.4 or later).
- **URL in the agent's network, embedded window:** some web interfaces notice that they run in a frame and then leave out the header and content (WatchGuard Firebox) or stop working. Bastion now hides the frame from all pages, not just those of one vendor.
  - Interfaces that consist of frames themselves stayed blank and now appear. Links and forms that replace the whole page work in the window, too.
  - Full screen and copying to the clipboard are possible in the window.
  - If a page still fails because of the frame, Bastion offers to open it in its own tab.
- Whatever failed to load in the tunnel is now in the server log with the reason, connection errors also in the agent log (agent 0.103.4 or later). Script errors of the page, requests without an answer and attempts to open a WebSocket are logged as well. Anything after “?” in the address is left out.
- Opening or reloading the page of a device, customer, site, user or any other entry that no longer exists now leads to the matching list with a short note instead of an error page.
- The “Antivirus” tab no longer stays empty when the address has an unknown word such as “constructor” after the #. Input containing line breaks always takes up a single line in the server log.

## [0.107.0] - 2026-12-28

Agent version: 0.103.3 (unchanged). Devices with older agents stay managed as before.

### Added
- **Much finer permissions:** 157 permissions have become 557. Viewing, using, changing and deleting can be granted separately almost everywhere, for example starting services without stopping them, or viewing users without their sign-ins. Every settings page and every server role has its own permissions, too.
- **New role page:** 16 areas with topics to expand. For each area and topic you choose “Nothing”, “View”, “Use” or “Change” with one click, and below you can tick every single permission. A search and filters for granted, dangerous and new permissions help you find things.
- **Dangerous permissions** are marked, for example a shell as SYSTEM, viewing passwords or restoring Bastion. No level switches them on; you always tick them one by one.
- **Compare roles:** the “Compare” tab puts roles side by side and shows only the differences if you like.
- **Users with their own permissions:** the user's page shows what comes from their role and what additionally applies only to them or only to one customer.
- If a permission is missing, the message now names exactly which one.
- API and MCP check the same permissions. The previous permission names still work in the API and stand for all permissions they have become.

### Changed
- **The update changes nothing for anyone:** roles, users, API keys and AI programs can do exactly the same as before. Every old tick becomes the matching new ones.
- Permissions added by future versions are only included in full access by default.
- Buttons, menu items and fields you have no permission for do not appear or are locked.
- People who can create users but not change roles cannot assign a role with more permissions than their own, nor change accounts that have more.

## [0.106.0] - 2026-12-28

Agent version: 0.103.3 (new, required for “Query live” on agent status and restart status and for fresh package lists from APT and DNF). Devices with older agents stay managed as before.

### Added
- **Context menu in every list:** every table row in Bastion now has a right-click menu with everything the row can do: open, open in new tab, details, its buttons, switch on and off, add to favorites, select and delete. Dangerous actions are at the bottom and ask for confirmation as usual. Only actions you have the rights for are offered. Lists added later get the menu automatically.
- **Copy with a right-click:** the value under the pointer, the entire row (fits into any spreadsheet) or the selected text. Passwords and keys are excluded; copy those with their own button as before.
- **Dedicated menus** for sites on the world map, customers, sites, networks and discovered addresses in the topology, conversations in the chat, alarms in the cockpit, software updates, events in the event viewer and checks in a check package.
- Printers, shares, power plans and other infrastructure lists now also offer "Open device" and "Open in new tab" in the menu.
- In input fields and while holding Shift, the browser's own menu appears as before.
- **Everything stored and live:** details of VMs and containers replace the stored state after every live query. If the device is offline, you see the last one.
- **Up to date right after an action:** when you start or stop a service, a VM or a container, change a user or sign someone out, Bastion reads that part again, also for actions through the API and MCP.
- **Agent status and restart status** have their own "Query live" button (agent 0.103.0 or later).
- **Event viewer:** if the device does not answer, a button leads to the stored errors and warnings.
- API and MCP: with `refresh`, the lists (services, software, updates, users, containers and more) query the device live.
- OPNsense: every area shows when it was last read.
- **Package catalogs:** under Settings → “Package catalogs” you choose for each source (WinGet, Homebrew, APT, DNF) how often Bastion fetches the catalog: from hourly to once a day, custom or only by hand. The default stays once a day. “Load now” fetches a catalog right away at any time, also directly in patch management.
- Devices with APT or DNF refresh their package lists before they deliver the catalog (agent 0.103.1 or later), so nothing that was just released is missing.
- **Delete old versions of your own packages by age and number:** Bastion deletes a version only when it is older than the period and no longer among the latest versions to keep (suggested: the last 10). Set both under Settings → "Package storage" and change them for a single package if needed. It also shows which versions would be affected right now. By default Bastion deletes nothing. The newest approved version is always kept, as is every version a configuration specifies.
- **New Windows Defender detections** are reported by the device immediately instead of with the next inventory (agent 0.103.1 or later).
- **Scan at restart with Windows Defender:** If the system drive is protected with BitLocker, Bastion warns you beforehand, because Windows may ask for the recovery key when starting. You also see whether Bastion has the current key stored. If you like, a checkbox suspends BitLocker for this restart only, it is off by default. Through the API and MCP, the scan only starts once the note has been confirmed.
- After the scan at restart, its result is shown on the “Virus scanner” tab, even if it did not run at all (agent 0.103.2 or later).
- **Jobs in two tabs:** “Global jobs” shows what applies through assignments or to several devices, “Single devices” the jobs for exactly one device, both with a count. A link to a job opens the right tab. The filter “Only one device” is gone.
- API and MCP: `uninstall_app` also uninstalls own packages.

### Changed
- **Tabs on devices and customers:** if they do not fit into one row, they now continue in a second one instead of being moved sideways. On phones it stays one row that you can swipe. The switch under “My account” → “Display” is now called “Show all tabs”.
- **PCs no longer have a “Server roles” tab:** If something like a backup or Hyper-V runs on a device that is not a server, it now has its own tab with its own name there, for example “Backup”. Servers stay as they are, and old links keep working.
- **Own packages:** “Uploaded by” and “Uploaded on” are two columns, each with its own filter.
- **Windows Defender, “Allow”:** Defender knows some files under several names and, after one is allowed, blocks them under the other. Bastion now says so beforehand. If Defender blocks an allowed threat again afterwards, the detection shows “Allowing has no effect” (agent 0.103.1 or later), an exclusion for the file or folder then helps.
- **Detections from downloads:** Bastion now only stores the address without the part after the question mark, which often contains access keys. The server shortens existing entries on its first start. The details now show the address under “Downloaded from”.
- Detections that are no longer active according to Defender are no longer shown as “Open” (agent 0.103.2 or later).
- **Jobs:** When a device is waiting because another job is still running there, it now says so. For messages, the job shows whether they were confirmed or answered.
- **Jobs stay when their device no longer exists.** Until now, Bastion silently deleted a job that was only for one device. Now the job says “Its devices no longer exist”, and the activity feed gives the reason.
- **History in patch management:** Finished orders show as finished at once instead of after 10 to 20 seconds. Installs, updates and uninstalls started on the device page, through pending software updates, vulnerabilities, jobs, the API and MCP now appear in the history as well.
- **Causes of errors:** Bastion recognizes more causes, for example a missing transform file, a missing drive, a version the package source no longer has, or a package source that is not set up. Advertising and hints at the end of the output no longer count as the cause. If there is no log, Bastion no longer points to one.

### Fixed
- An incomplete answer for "More sources" no longer replaces the stored state.
- The restart status with several reasons was only half translated in English.
- The outage report of a site only opened when the server ran in the UTC time zone; otherwise an error page appeared.
- Moving several devices to another customer or site at once failed with an error if they were already assigned to a site.
- Large catalogs from APT and DNF, such as Debian “main” or Ubuntu “universe”, never arrived and failed with “The answer is too large”. With agent 0.103.1 they arrive in full.
- With the mouse over a submenu on the left, for example in the inventory, the wheel first moved the list on the right. Now only the menu scrolls there, and it always reaches down to the bottom of the screen.
- Antivirus: Bastion now rejects an unknown type of scan sent through the API or MCP. Previously a quick scan ran silently.
- Windows Defender: When you reset a value to “Not specified”, Bastion now tells you that the last value stays on the device. Previously it said “Configured on the device”.
- **Error 400 when deleting a package storage:** When a page had refreshed itself in the background, newly added buttons and forms were missing their security key. The click then ended on an error page of the browser. This affected all pages.
- If a page really has been open for too long, Bastion now says so in plain words and leads back instead of showing "HTTP ERROR 400".
- Making another package storage the default sometimes failed with an error.
- A running Windows Defender scan can be cancelled again (agent 0.103.1 or later).
- For Windows Defender, the activity feed shows the names of detections instead of only their numbers.
- Remote Desktop: the license packs built into Windows no longer count as installed licenses, and the role is read reliably (partly agent 0.103.1 or later).
- Devices without a battery no longer report a missing power supply for firmware updates (agent 0.103.1 or later).
- **Restart and shutdown without “Force programs to close” no longer discard unsaved work** (agent 0.103.2 or later). The agent first signs out all users one after another, and every program may refuse. The device then keeps running, and the job says which user held it up and who is already signed out. With a locked screen and in disconnected sessions, the agent asks the programs itself and names the one that refuses (agent 0.103.3 or later). If in doubt, the device does not restart.
- If nobody is signed in when a job restarts a device, the run says so instead of showing a warning that never happened.
- If a package does not exist in the package source, Bastion says exactly that. For Chocolatey, the message shows the reason instead of just “assistance.” (agent 0.103.2 or later).
- After Chocolatey is freshly set up, the package sources are added right away and the first install works (agent 0.103.1 or later).
- Bastion now recognizes programs such as “WinMerge x64” as installed, in the kiosk too. If WinGet says “already installed”, the kiosk button no longer jumps back without a word.
- Installing as the signed-in user with elevated rights failed with 0xC0000022 in WinGet (agent 0.103.1 or later).
- Own packages: “Try again” after a failed test run starts another test run instead of asking for a release.
- Scan at restart: Bastion reported success even if Windows refused it. The agent now waits for the answer from Windows. Shortly after startup it tries several times and otherwise says what the reason is (agent 0.103.2 or later).
- Jobs at system start with “Immediately after the start” begin a few seconds after the connection instead of only after up to 50 seconds.
- If someone has disabled the scheduled task of the guard on Windows, the agent switches it on again (agent 0.103.2 or later).
- Selection lists for assignments always show the same entries when there are very many devices.
- Jobs: Without a selected job, the right side said “No job matches the filter” although there were matching jobs on the left.
- **Local accounts on Windows:** Newly created accounts were marked “password not required”, including the admin account of Bastion. The password still applied, but Windows would later have allowed an empty one. The agent now removes the mark, for existing accounts with the next password change through Bastion (agent 0.103.3 or later).
- **Installation commands for Windows:** After “Fertig”, a red message from `Remove-Item` could still appear while cleaning up if Windows abbreviates the user folder (such as `ERIKA~1`). This affected Bastion Connect and the agent. Everything was installed anyway, only the folder in Temp was left behind.
- Umlauts in the output of older Windows programs such as msiexec are readable again (agent 0.103.1 or later).

## [0.105.0] - 2026-12-28

Agent version: 0.102.0 (new, required for the new services under “Server roles” and for VMware), Bastion Connect: 1.20.0. Devices with older agents stay managed as before. DHCP scopes, DNS zones, shares and printers stay under “System” there.

### Added
- **“DHCP” under “Server roles”:** scopes with usage, leases, reservations, options, filters and failover. You can create scopes, check them for conflicts first, turn a lease into a reservation and block MAC addresses.
- **“DNS”:** zones, records, forwarders and cache. Records that Active Directory needs are locked.
- **“File server”:** shares, open files, sessions, drives, shadow copies and quotas. Plus DFS with folders, targets and replication, and Bastion counts the waiting files on request.
- **“Print server”:** printers, jobs, drivers and ports. “Fix stuck job” works step by step and only restarts the print spooler when nothing else helps.
- **“Terminal server” in more detail:** sessions, collections, published programs, profiles and licenses.
- **“WSUS”:** computers, updates, groups and synchronizations, approve or decline updates, clean up the server.
- **“Certification authority”:** issued and revoked certificates, open requests, templates and revocation lists. Bastion warns about templates that let anyone obtain a certificate for someone else. Bastion never reads the private key of the authority.
- **“Failover cluster”:** nodes, roles, disks, networks and events. Bastion tells you how many more nodes may fail and checks before draining whether the others have enough room.
- **Hyper-V replication** in the “Hyper-V” area: state of every copy, test failover always without network, planned and emergency failover, reverse the direction and set up replication.
- **VMware ESXi and vCenter:** a page of its own on the network device, queried by an agent in the same network. Virtual machines, snapshots, datastores, networks, hosts, hardware and events, plus starting, shutting down, snapshots and maintenance.
- **VMware alarms:** if you acknowledge an alarm in Bastion, it is also acknowledged in vCenter. Without a vCenter, Bastion derives the alarms from the messages of the host. On request they also appear under “Alarms”, this is off by default.
- **Two new checks:** “Server roles” reports what needs attention on a service, “VMware alarms” the alarms from vCenter or ESXi.
- **Inventory and live queries** everywhere. The result replaces what has changed in the inventory. If a device is offline, Bastion shows the last state.
- **Right-click menus** in all new tables, and the **search on the device** covers the new content.
- **New permissions** per service for viewing and managing. After the update only full access has them.
- API and MCP: state and every action of the new services and of VMware.
- **Detailed log** in the agent and on the server. Passwords and keys never appear in the log.
- Demo: examples for all new services, one vCenter and three ESXi hosts.

### Changed
- “DHCP scopes”, “DNS zones”, “Shares” and “Printers” under “System” lead to the new areas on servers as soon as the agent is new enough. On PCs everything stays where it was.
- Bastion now translates texts with several sentences one sentence at a time. Before, some of them stayed half German.

## [0.104.0] - 2026-12-28

Agent version: 0.101.0 (new, required for databases, Exchange, web servers and the use of certificates), Bastion Connect: 1.20.0. Devices with older agents stay managed as before. SQL Server, websites and Exchange stay under “System” there.

### Added
- **“SQL Server” under “Server roles”:** instances, databases with size and last backup, SQL Agent jobs, sessions and settings. You can back up databases, check them for damage, start jobs and end sessions that block others.
- **Set up access to SQL Server:** by default the agent may not read anything there. Sign in once with an account or run the shown command yourself. Bastion does not store the password.
- **Backups do not disturb Veeam:** by default Bastion backs up SQL databases as a copy, so the chain of other programs stays intact.
- **“PostgreSQL” and “MySQL and MariaDB”:** on Linux databases, sessions, users and settings, plus backup, cleanup, cancelling queries and blocking sign-ins. On Windows version, data folder and restart.
- **“Exchange”:** state, components, databases, mailboxes and queues, plus maintenance mode and mailbox limits. Tracking emails needs its own permission and never shows the content.
- **“Web server”:** IIS, nginx, Apache and Caddy with websites, application pools, certificates and errors from the log. On Linux Bastion checks the configuration before reloading it.
- **Notes in plain words:** every service shows at the top what needs attention, what it means and what you can do.
- **“Certificates” page** under “Updates & security”: the certificates of all devices with remaining time and who uses them. Hide with a reason, delete unused ones on Windows, query everything live. Bastion never reads private keys.
- **Adjustable limits:** yellow from 30 days, red from 7, certificate authorities yellow from 60. Certificates that renew themselves are only reported when that fails. The same limits apply to the “Certificates” check.
- **Live queries** everywhere. The result replaces what has changed in the inventory.
- **Right-click menus** in all new tables, and the **search on the device** covers the new content.
- **New permissions** per service for viewing and managing, plus “Track emails in Exchange” and “Hide and delete certificates”. After the update only full access has them.
- API and MCP: state and every action of the services, plus “list_certificates”, “refresh_certificates”, “hide_certificates”, “show_certificates”, “delete_certificates” and “set_certificate_rules”.
- **Detailed log** in the agent and on the server. Passwords never appear in the log.
- Demo: examples for all services and certificates.

### Changed
- “SQL Server”, “IIS websites” and “Exchange” are no longer under “System” but under “Server roles” as soon as the agent is new enough.

## [0.103.0] - 2026-12-28

Agent version: 0.100.0 (new, required for Active Directory, group policies and Entra Connect), Bastion Connect: 1.20.0. Domain controllers with older agents keep showing the AD users on the “Users” tab.

### Added
- **“Active Directory” under “Server roles”:** the domain as a tree like in “Active Directory Users and Computers”, with search, context menus and an overview of what is wrong right now.
- **Users, groups, computers, contacts and folders:** create, edit, rename, move and delete them, also several at once. You can also unlock accounts, reset passwords, change members and view all attributes.
- **Moving with a preview:** Bastion tells you beforehand which group policies will apply and which will no longer apply.
- **“Offboard employee”:** disable the account, replace the password, remove it from all groups and move it, all in one step.
- **“Check accounts”:** locked, expired and long unused accounts, passwords about to expire and accounts with outdated encryption. For locked accounts you see which device sent the wrong passwords.
- **Computers** are linked to their devices in Bastion. One click shows the computers without an agent.
- **Replication:** which domain controller replicates with which, errors in plain words, start replication by hand and move the operations master roles.
- **Recycle bin:** restore deleted accounts including their groups, turn the recycle bin on.
- **Password rules** of the domain and for single groups: view, create and change them.
- **Group policies:** all policies with their content, links and the devices they reach. “Why does it not arrive?” checks folder, inheritance, groups, filters and replication step by step. Policies are still edited in the Microsoft console.
- **Group policies on the device:** the “System” tab shows which policies really apply there and why others do not. “Reload” fetches them at once.
- **“Entra Connect” under “Server roles”:** last sync, runs and objects that do not reach Entra, with cause and solution. Start the sync by hand or pause it. Bastion warns about versions that will stop syncing on April 7, 2027. Bastion never lifts the brake against too many deletions.
- **Seven new permissions** for Active Directory and Entra Connect. Accounts with power over the whole domain can only be changed with a separate permission. Whoever could view users or reset passwords before can do so here after the update. At first, only full access has everything else.
- **Inventory and live query:** everything is stored and can be queried live, the result replaces the stored state. If the server is offline, Bastion shows the last state.
- **Search on the device** also finds accounts, groups, computers and policies of the domain.
- API and MCP: 39 new functions for Active Directory, group policies and Entra Connect.
- **Detailed log:** agent and server record what they read and change. Bastion never stores new passwords, and they do not appear in any log.
- Demo: three domains with examples of all of this.

### Changed
- The list of AD users, “Unused accounts” and “Domain controllers” are now under “Active Directory” as soon as agent 0.100.0 runs on the server.

## [0.102.0] - 2026-12-28

Agent version: 0.99.0 (new, required for Proxmox, Synology, Cove, NAKIVO and Acronis and for cancelling), Bastion Connect: 1.20.0. Devices with older agents stay managed as before and keep showing backups by Veeam and Windows.

### Added
- **“Server roles” tab on devices:** Hyper-V, Proxmox, Docker, terminal server and “Roles & features” now share one tab with a grouped menu on the left. A dot shows where something is wrong. The overview has a tile with the state of each service. The menu can be collapsed and becomes a picker on phones. Old links keep working. API and MCP: “device_server_roles”.
- **“Backup” under “Server roles”:** all jobs with state, last good backup, target and schedule, plus the latest runs. Every run shows its machines and the log.
- **Errors in plain words:** if a run failed, you see the cause, what you can do and the original message of the program.
- **More programs:** besides Veeam and Windows Backup now also Proxmox Backup Server, Proxmox VE, Synology Active Backup for Business and Hyper Backup, Cove Data Protection, NAKIVO and Acronis.
- **Veeam Backup & Replication 12 and 13:** the agent reads from the Veeam module whether it needs PowerShell 5.1 or 7 and otherwise tries the other one. If PowerShell 7 is missing, you install it right on the device.
- **Start and cancel:** normal or as a full backup, on Proxmox VE also only for the failed machines. Cancelling works at once, with some programs also after the current machine. Not every program allows both, Bastion only shows what works.
- **Pruning on Proxmox Backup Server:** a preview shows which backups will go before anything is deleted.
- **“Backups” page:** all servers with backups across all customers, plus all runs and the servers without a backup. Start several jobs or all failed ones at once. If a server needs no backup, hide it with a reason.
- **“Too old”:** if a backup comes much less often than usual, Bastion warns even if the last run was good.
- **Live query** on the device and on the “Backups” page. The result replaces the stored state.
- **Context menus** for jobs, runs and servers.
- **Four new permissions:** cancel backups, prune old backups, store the sign-in for backup programs and hide servers without a backup. After the update only full access has them.
- API and MCP: “list_device_backups”, “device_backups”, “start_backup”, “stop_backup” and “exempt_from_backup”, pruning through the actions on the device.
- **Detailed log:** agent and server record which programs they find, what they start and why a query fails. Passwords never appear in the log.
- Demo: examples for all programs except Synology.

### Changed
- “Backup” is no longer under “System” but under “Server roles”.

## [0.101.0] - 2026-12-28

Agent version: 0.98.0 (new, required for own packages), Bastion Connect: 1.20.0 (unchanged). Devices with older agents stay managed as before, Bastion skips own packages there.

**For the compose file:** to keep own packages in a folder on the host, add the line `- ./pakete:/pakete` to `volumes` of the `server` service. The folder must belong to the user of the container (`mkdir -p pakete && sudo chown 1654 pakete`). Without the line the packages go to the `server-data` volume and everything still works.

### Added
- **Own packages in patch management:** upload MSI and EXE files and roll them out like packages from WinGet, with configuration, schedule, several assignments, exceptions and history.
- **Bastion recognizes the installer:** MSI, Inno Setup, NSIS, InstallShield, WiX bundle, Squirrel and MSI in EXE. It fills in name, version and matching parameters right away.
- **Versions:** if you like, try a new version on one device first. It is rolled out once you release it. A release can be taken back.
- **Placeholders in parameters:** `{{Paketordner}}` (package folder) and your custom fields of device, site and customer. The preview shows the finished command for a device and what is still missing. If a value is missing, nothing starts. Password fields only appear as dots and never in the log.
- **Up to 20 extra files** per version, for example answer files. Packages can apply to one customer only.
- **Already installed?** Bastion also recognizes a package that somebody installed by hand. "Installed as" helps where needed. It can then be updated and uninstalled just the same.
- **In the kiosk** configurations offer own packages too.
- **Installation errors** also show own packages, with error code, log and cause in plain words, whether by schedule, by hand or from the kiosk.
- **Jobs** can uninstall own packages too.
- **Settings → System → Package storage:** packages are stored locally, in S3 or on SMB, NFS, SFTP, FTPS and WebDAV. You can add several locations, test the connection and move packages. Plus limits for file size, disk space and parallel downloads. By default Bastion never deletes old versions.
- **S3 directly:** if you like, devices download straight from the storage with a temporary link. Off by default.
- **Security:** every order is signed and only valid for one device. The agent checks every file before it starts anything.
- **New permission** to manage own packages. After the update only full access has it.
- API and MCP for own packages and package storage. Releasing only works in the web interface, uploading does not work via MCP.
- **Context menus** for packages and versions, and a detailed log on server and agent.

### Fixed
- No configuration for program packages could be created via API and MCP, the list of packages never arrived.

## [0.100.0] - 2026-12-28

Agent version: 0.97.0 (new, required for prompts from jobs and the “Virus scanner” tab), Bastion Connect: 1.20.0 (new, for the window shown then). Devices with older agents stay managed as before. If a job asks the user there, Bastion reports that the agent is too old.

### Added
- **Jobs** under Automation: Bastion runs tasks on your devices on schedule or by hand. You can choose CMD command, restart or shut down, control services, uninstall software, Wake-on-LAN, message to users, maintenance mode and vulnerability scan. PowerShell and Bash scripts will follow later.
- **For whom:** a job applies to any number of assignments, to single devices or to both. If it reaches a device several times, it still runs there only once. New devices join by themselves.
- **Schedule:** fixed times daily, weekly, monthly, quarterly or yearly, a fixed interval (optionally from system start), once, once per device or none at all. Plus "At system start" with a delay and catching up on missed runs. All times are in the local time of the device.
- **Restart with a prompt:** the user sees the same window as after Windows updates and can postpone up to three times. If you like, a device only restarts when a restart is needed or the last one was long ago. "Force programs to close" is off by default.
- **Runs:** every run with result, duration and steps. Failures show the cause in plain words, the error code and the output, and you can get everything as a text file. From there you run the job again or cancel a run.
- **Restarts:** an overview of all devices with uptime, pending and scheduled restarts. From there you schedule restarts for several devices, call them off or query the current state live.
- **"Jobs" tab on the device:** the jobs from assignments, those only for this device, and the history. "New job" in the device menu creates a job just for this device. "Cancel" ends it with all further runs, the history stays.
- **Alarms of jobs:** "Alarms" now has a second tab "Jobs" with the last run per job and device. Alarms can be confirmed, snoozed or closed with "Done" and a comment. Once the job succeeds again, the alarm closes by itself.
- **In assignments** you can choose jobs directly, and every assignment shows which jobs use it.
- **Inventory:** after a job controlled services or uninstalled programs, Bastion queries the inventory of the device again right away.
- **Context menus** in all lists of jobs. The menu now also opens inside windows.
- **Settings → Monitoring → Jobs:** delay after system start, defaults for catching up and alarms, and how long the history is kept.
- **Three new permissions:** "View jobs", "Run jobs" and "Manage jobs". You always also need the permission for what the job does. After the update only full access has them.
- API and MCP: 26 new functions for jobs, runs, alarms and restarts.
- **“Virus scanner” tab on the device:** all detected virus scanners with their state, also on Windows Server without Security Center, plus Linux and Mac. Bastion shows how it detected a virus scanner.
- **Windows Defender on the device:** scan, update and configure it, remove threats, restore files from quarantine, manage exclusions. Turning protection off needs its own permission, a reason and a time limit, after which the agent turns it back on by itself.
- **“Windows Defender” page under “Security”:** state of all devices, defaults globally, per customer, site or device, exclusions, threats and quarantine. By default Bastion does not set anything.
- Scans and updates can be started for ESET, Kaspersky and Bitdefender, scans for Sophos, both for ClamAV.
- **Three permissions for it:** operate virus scanners, configure Windows Defender and weaken Windows Defender. After the update only full access has them. The API and MCP cover all of it as well.
- **Detailed log:** server and agent record why a job starts, waits, is dropped or fails.

### Changed
- “Defender exclusions” are now in the “Virus scanner” tab instead of under “System”.

## [0.99.0] - 2026-12-28

Agent version: 0.96.1 (new, required for kiosk, package catalog and extra parameters), Bastion Connect: 1.19.0 (new, required for the kiosk). Devices with older agents stay managed as before.

### Added
- **Software packages in patch management:** WinGet, Homebrew, APT and DNF now have their own areas with the tabs "Catalog", "Configuration", "Exceptions" and "History". Own packages will follow later.
- **Catalog:** all packages of the source with package ID, publisher, version, and on how many of the selected devices they are installed or need an update. Search everywhere or only by name, package ID, publisher, keyword or command. With WinGet you can choose an older version. For APT and DNF the catalog comes from the package sources of the devices.
- **Query live:** what is installed on the devices comes from the inventory. "Query live" asks the selected devices right away and replaces the stored state. If a device is off, the last state applies.
- **Install directly:** choose devices, choose a package, done. The window shows the target devices, "Run as" and, if you like, extra parameters. If a device is off, it installs as soon as it is back.
- **Configuration:** defines for any number of assignments which packages Bastion installs and keeps up to date, only updates, or whether it updates everything from this source. Either the latest or a selected version applies. In the "Assign packages" window you search the catalog and add several packages at once. If several configurations match a device, all of them apply together. Tags help you sort and find them.
- **Schedule:** fixed times (up to twelve a day) or a fixed interval: every hour, every 2, 4, 6 or 8 hours, or your own from 15 minutes, optionally counted from system start. Plus "Run at system start" and catching up on missed times.
- **Fixed interval for Windows updates too:** the policies now also know "At a fixed interval" with "From system start".
- **Exceptions:** Bastion neither installs nor updates these packages, for all devices, one customer or one assignment. This also applies by hand and in the kiosk, and they do not count as pending.
- **History:** every installation, update and removal with trigger, configuration and result. For errors you see the cause in plain words, the error code and the log from the device. From there you retry or add an exception. Skipped entries are hidden at first.
- **Right-click menus** in catalog, configuration, exceptions and history, with the matching actions for every row. Configurations can also be duplicated there.
- **Kiosk in the agent window:** users on Windows, Mac and Linux with a graphical desktop install approved programs themselves, without administrator rights. The programs are listed one per line, grouped by the name of the configuration, with search and filter. You decide per configuration whether users may also uninstall. Kiosk and uninstalling are off by default.
- **Programs that are already installed are recognized**, no matter whether they came from Bastion, by hand on the device or from the kiosk. On Windows, Bastion then also updates and uninstalls them, in the kiosk as well. On the Mac this works for programs managed by Homebrew, on Linux for everything from APT and DNF. Scheduled configurations leave programs installed by hand alone and note that in the history.
- **Your own package sources for Windows:** if the package manager is missing on a device, Bastion sets it up itself before the first installation, also for configurations and the kiosk. Before every job the agent also checks whether it is up to date and otherwise updates it first. If that fails, the job continues with the existing version and the log names the reason.
- The permission "Manage patching" decides who may change configurations and exceptions. Installing and uninstalling use the existing software permissions, extra parameters also need "Remote shell".
- API and MCP: 22 new functions for catalog, configurations, exceptions and history.
- **Detailed log:** server and agent record why a configuration runs, what it skips and how each installation ended. Extra parameters never appear in the log.
- Demo: examples for all four sources.

### Changed
- The agent window is slightly wider.
- Assignments also show package configurations and exceptions under "Used in".

### Fixed
- A sign-in without a user name or password, for example from a program without a browser, showed up as a crash in the error log. Now it simply says that the user name or password is wrong.

## [0.98.0] - 2026-12-27

Agent version: 0.95.1 (new, required for patch management on Windows), Bastion Connect: 1.18.1 (new).

### Added
- **Patch management for Windows updates** under Updates & security → "Patching", with seven tabs. WinGet, Homebrew, APT, DNF and own packages will follow later.
- **Category:** By default every update has the severity Microsoft gives it. If it has none, the default of its category counts, for example "Important" for security updates. If you set one for a category yourself, it takes precedence. You can also add a delay in days. New categories show up by themselves. Four are there from the start: **"Driver"**, **"Firmware & BIOS"**, **"Feature updates"** (a new Windows version such as 26H2) and **"Optional updates"**. Only their own category counts for these updates, by default with "Others". In new policies, they are only installed by hand.
- **Pending updates:** all missing Windows updates on all devices with the rule that applies and the next slot. You can schedule selected updates for now, for the next slot of a policy or for a time of your own, with a restart if you like.
- **Optional updates**, for example a preview of next month, are shown there as "Optional" and never count as pending. By default they are only installed by hand, you set that with their category.
- **Policies:** "Allow", "Manual" or "Ignore" per severity, plus a schedule (immediately, daily, weekly, monthly on a day or for example on the second Thursday, up to four times of day) and seven ways to restart afterwards. A policy can have any number of assignments. If several hit a device, the higher priority wins.
- **Install on restart:** If you like, Bastion also installs whatever the policy allows shortly after each restart of the device, in addition to the times of day.
- **Catch up on a missed time:** If the device was off at that time, it can install as soon as it is back, on the same day or until the next slot. Bastion then never shuts a device down and only restarts it if Windows needs it.
- **Pause Windows updates:** While a policy is paused, neither Bastion nor Windows installs anything by itself. If you like, set an end, after which it continues by itself. You can still install by hand in Bastion.
- **Restart with a prompt:** The signed-in user may postpone the restart as often as you allow, by 15 minutes to 8 hours each time. If nobody is signed in, the device restarts right away. Bastion Connect shows the message with your logo and color and the buttons "Postpone" and "Restart now". The button names the time until which the restart is postponed, for example "Postpone until 16:00". The message also says how often the restart has been postponed and when the device will restart by itself at the latest. Once postponing is no longer possible, a warning with the time appears 30, 15, 5 and 1 minute before. You set these times per policy.
- **Automatic updates of Windows** are only switched off on devices with an active policy. Customers with a WSUS or their own management simply get no assignment and stay untouched. Anyone searching for updates on the device itself still sees all of them, including those blocked in Bastion. Windows 11 then only installs them after a click on "Download & install all". Every five minutes the agent checks that they are still off and switches them off again if not. When the policy no longer applies or no longer installs anything, it restores the old setting and Windows gets its updates by itself again.
- **Updates for other Microsoft products** such as SQL Server: With an active policy, Bastion switches this Windows setting on. It stays on even if the policy no longer applies later. Devices that never had one and devices with a WSUS stay as they are.
- **Block updates:** rules by KB number, update ID, title or category, for all devices, one customer or one assignment. They take precedence over every policy. Bastion does not install blocked updates manually either and no longer counts them as pending anywhere.
- **Manual installation** for everything you want to approve by hand, and **History** with all installations, what triggered them and, for errors, the cause in plain words together with the log. If an update was already installed before it was Bastion's turn, it says "No longer needed". If Windows only installed an update with errors, it says "Partially failed". If Windows reports success but offers the update again after the restart, it says "Pending again" with advice. The details also show how the whole run ended.
- **Update control:** shows for each device who installs the updates: Bastion, Windows (also through a WSUS) or nobody, with the reason. Paused devices are listed separately.
- **On the device** the "Updates" tab shows the card "Applicable patch rules" with all assignments, the policy that wins, the next slot and the block rules. If a device gets no updates at all, a red notice gives the reason and the solution.
- **Agent status on the device:** Hover over "Windows automatic blocked" to see what it means, where the updates come from and when the device last reported it.
- Assignments: new action "Patch policy".
- **Assignments show where they are used:** On the page of an assignment, "Used in" lists all patch policies, check packages, block rules and settings as well as other assignments that use it. "Uses itself" shows the assignments in its own conditions and exceptions. A click takes you straight there. The "Used in" column now counts everything. API and MCP: "assignment_links".
- New permission "Manage patch management" for categories, policies and block rules. Anyone who may install updates may schedule them.
- **New chat:** The button on the "Chat" page and in the chat window at the top starts a chat without opening the device first. You search by customer, site, computer name, user, contact or phone number, and tags, notes, custom fields, serial numbers and IP addresses count as well. Customer and site narrow down the list, "Signed-in only" shows who is at the device right now.
- **Contacts in a new chat:** If the search finds a contact, it shows them and the devices at their site, users with the same name first. If there already is a chat with someone, that one opens. If the device is off or nobody is signed in, the message arrives at the next sign-in.
- API and MCP: read and change everything in patch management. Through MCP every change needs a plan unless you have allowed changes without a plan.
- **Detailed log:** For every Windows update the agent records the reason and the result, along with changed settings, blocked updates and postponed restarts. The server log says why a scheduled run starts, is skipped or is caught up, which updates are left out and whether a restart follows.
- Demo: examples of policies, block rules and categories.
- **“About …” page:** A click on the name at the bottom left opens it. The name comes from Settings → Branding → “Name”; without an entry of your own it says “Bastion RMM”. The overview shows version, build date, agent version, database, uptime, license and source code and is open to everyone who is signed in.
- **Contact in the branding:** Company, address, e-mail, phone and website can be shown on the “About …” page so that everyone knows who helps with questions. Empty fields are left out.
- **Error log:** The server remembers every request it answered with an error (status 400 to 599, except 401 and 404), errors in messages from the agents and crashes in the background. For each one, it says in plain words what happened and what you can do, plus the technical details to copy. At most 100 entries are kept, identical errors share one row with their count. Bastion makes passwords, tokens and keys unreadable before saving.
- New permission “View the error log”. After the update, only roles with full access have it.
- **Components:** all programs, libraries and data from others that are part of Bastion, with version, purpose and license. Every build reads the versions from the project files itself.
- API and MCP: read the overview, components and error log, delete entries from the error log and change the contact in the branding.
- **Device tabs in one row:** All tabs of devices and customers are now in one row, with the most used ones first. If they do not all fit side by side, move the row sideways with the arrows. If you turn off "Tabs in one row" under "My account" → "Display", the rest is under "More" instead.
- **Search in the settings** now also finds single permissions and pages that are not part of the settings, for example "Patching → Policies".
- **Uninstall tracked to the end:** When you remove a device with uninstall, it stays listed as “Being uninstalled” until it confirms that the agent is really gone. Until now it disappeared as soon as the agent started.
- **If the uninstall fails**, the device shows the cause in plain words, along with the error code, the log from the device and a command for uninstalling by hand. “Try again” starts it once more. If there is no answer for 20 minutes, it says “Uninstall not confirmed”. This needs agent 0.95.0, older agents still disappear right away. API and MCP show the state under “removal” and offer “retry_device_uninstall”.
- **Agent gone, only remains left:** If another program still holds a file in the program folder, Windows deletes the rest at the next restart. The device then says “Agent gone, remains left” and offers “Delete entry” instead of “Try again”, which would never get there. If the agent has been installed again before the restart, nothing is touched. This needs agent 0.95.1.
- **Delete customers and sites along with their devices:** Until now this only worked once no devices were left in them. A warning now lists all devices by name, including those that are offline, and says that the RMM agent will be uninstalled on them. You confirm by typing “remove”, as when removing a device. Without devices the simple question stays.
- **Wait or delete immediately:** Either the customer or site stays as “Being deleted” until all agents are gone, with the state of each device and “Cancel deletion”. Or everything disappears right away and each agent uninstalls itself the next time it reports in. This works with older agents too.
- **Only devices that were really deleted** receive this order. An agent that Bastion simply does not know, for example after restoring an older backup, is only turned away as before. If you reinstall the agent on a deleted device, it registers anew and stays.
- You can delete several sites of a customer at once, even with devices in them. While a customer or site is being deleted, no new device can be added to it.
- Deleting with devices also requires the permissions “Remove devices” and “Uninstall agent”. API and MCP: “delete_customer” and “delete_site” accept “withDevices” and “now”, and there is a preview and a way to cancel. Without “withDevices” they refuse as before if there are still devices.

### Changed
- **Sidebar reorganized:** Network and Updates & security are groups of their own, rows are closer together, and "Settings" is always visible at the bottom. Planned features are still listed in pale text, hover over them to see that they are yet to come. The sidebar remembers how far you scrolled.
- **"Users"** is now in the settings under "Security & access", and "Sign-ins" is a tab there. Old links still work. The number of unconfirmed failed attempts is now next to "Settings".
- **The "…" menu on the device** is divided into submenus and now fits on every screen. The right-click menu has the same layout and can now also restart, shut down and schedule a restart.
- **My account** looks like the settings, with tabs and one shared save bar.
- **Patching:** The tables start further up. The sources are next to the heading, the explanation is behind an "i", and the selection fields are behind the "Filter" button, which also shows how many are currently hiding something.
- **"Global exceptions"** is now a tab under "Assignments". Old links still lead there.
- **Switches and checkboxes** can be changed by clicking anywhere in their row. The "i" and "Default" keep doing their own thing.
- Remote control and sensors: The text column is wider and no longer wraps after every other word. Use "Customize columns" to show "Version" and "Systems" of the sensors.
- **All pages refresh silently in the background** without reloading. Only what has changed is replaced. Scroll position, selected rows, filters, expanded sections and unfinished input stay as they are. While a dialog is open or you are typing, Bastion waits, and in a hidden tab it only catches up when you come back. This does not count as a visit under "Recently used" and does not postpone the sign-out when idle.
- **An open right-click menu stays open**, even when the page underneath refreshes. It only closes when you scroll yourself, click elsewhere or press Esc.
- **MCP: "Allow changes without a plan" now applies to everything.** If the switch is on for an API key or a connected program, Bastion no longer asks about anything, not even when deleting, for actions on devices, for changes to many devices or for scripts. Until now these still needed a plan. Only the role sets limits. **If you already have the switch on, this applies right after the update.** By default it stays off, and creating API keys through MCP is still not possible.
- The history of Windows updates now also stores Defender signatures and Store apps. They still do not count in the cockpit, and you can show them in the history.

### Fixed
- If the database went away briefly while the vulnerabilities were being fetched, the whole server stopped and restarted. It now keeps running and catches up on the fetch.
- Windows updates were shifted by the time zone in the history, one or two hours too early in Germany, and therefore appeared twice there. The new agent reports the correct time, and Bastion uses it to correct the latest entries of each device.
- Shortly after booting, Windows still refuses some queries. The agent now asks again soon instead of writing many warnings to the log, also for BitLocker. If Windows gives no reason, the error code is shown.
- If Windows installed only some of the updates, the whole job counted as successful. It is now called "Partially failed", also in the API and through MCP.
- An installed Windows update that was still waiting for the restart was offered for installation again after the next search. The new agent leaves it out until then.
- Agent version → "Additional programs": The device table made the page several screens long. There are now tabs, and the table ends at the bottom of the screen.
- Users: The role was cut off in the table.
- My account: The QR code for the authenticator app was unreadable and could not be scanned.
- **Settings and "My account":** Many switches could not be changed with the mouse. Instead the explanation opened, or nothing happened.
- On phones some menus, for example “…” on a device, extended beyond the edge of the screen.
- In English, devices and network devices could not be removed in the interface: Bastion asked for the word "remove" but only accepted "entfernen".
- If a device disconnected while the server was saving its check results, the log showed an error. Shortly after connecting, single results could be lost that way.
- **Installation on Windows:** If a first installation failed, the cleanup afterwards stopped at a missing task and left files behind.

## [0.97.2] - 2026-12-27

Agent version: 0.93.0, Bastion Connect: 1.17.2 (both unchanged).

### Added
- **All settings pages share the same layout**: a header with one sentence, the buttons and the tabs, followed by sections with the name on the left and the field on the right. Long explanations are behind an "i", rarely used settings under "Advanced".
- **One save bar per page**: As soon as you change something, a bar appears at the bottom with the number of changes, "Discard" and "Save". Changed rows are marked in yellow. This also applies to switches that used to save immediately.
- **Back to the default**: If a value differs, "Default: …" is shown next to it. One click restores it.
- **Own rules**: For the agent interface, admin passwords, remote control, RustDesk and chat, the global default and the exceptions have their own tabs. "+ Own rule" asks for level and target and then opens the window.
- **You can create, edit and delete all templates yourself**, including the built-in ones: for AI commands, OPNsense, MikroTik, check packages and assignments. One click brings back a built-in template you changed or deleted. A Bastion update does not overwrite your changes.
- AI commands: "Save as template" on every command. A template never has AI access.
- OPNsense: put new templates together entry by entry, without opening a firewall first.
- Check packages and assignments: a pencil in the selection opens the template directly.
- Notifications: "Test" is now available separately for Telegram, email and webhook.
- **API and MCP server** read and change template content, create AI commands from templates and reset templates. "test_notifications" has the new parameter "way" for a single channel.
- **New "Maintenance" page** after "Devices": all maintenance windows with customer, type, origin, next slot, devices and status, plus search, filters and CSV export. Click a row to open the window, click the number to see its devices.
- **Set maintenance mode** with name, description and period: once (also without an end), daily, weekly, monthly or hot standby. For all devices of a customer, one site or specific devices.
- **Hot standby:** maintenance ends for each device by itself as soon as it is back online after an absence.
- **Pause checks:** if you like, no checks run during maintenance either, otherwise only alarms are suppressed.
- Devices have a new "Maintenance" tab where you create maintenance, take the device out of a window or delete the window. You can also create it from the three-dot menu.
- **Right-click a device:** "Set maintenance mode" opens the window right where you are: in the device lists, the sidebar, the favorites and the topology.
- **Update restart:** when a monitored device restarts after updates, Bastion suppresses the alarm until it is back, for 60 minutes at most.
- Assignments: new "Maintenance" action for recurring windows based on rules.
- API and MCP: read, create, change and delete maintenance windows, take devices out and put them back.
- **Checks after a device starts:** When a device starts or restarts, its checks only run after a waiting time, 10 minutes by default. Services that take longer to start no longer raise an alert. You can change this under "Sensors & checks" in the new tab "Execution". A check that you run manually still runs right away. The waiting time does not apply to network devices without an agent.

### Changed
- **API: three addresses changed.** Changing, switching and deleting maintenance windows is now under `/maintenance-windows/{window}` instead of `/maintenance-windows/{kind}/{id}/{window}`. You need to adjust your own scripts; nothing changes for you in the MCP server.
- Running maintenance and existing maintenance windows are carried over during the update.
- New tabs, for example "Retention", "Storage space" and "Logs" under "Data & retention" or "Updates", "Backups" and "Logs" under "Maintenance". Old links and the search still lead to the right place.
- After saving, the tab you were in stays open.

### Fixed
- Right-clicking a device on the customer page, the site page and in the favorites: most entries were missing there, for example remote control, shell and BitLocker. The menu is now the same everywhere.
- Admin passwords: in the settings, no own rule for customers, sites or assignments could be opened.
- The entry "Data & retention" wrapped in the menu on the left.
- English interface: some texts in the settings were still in German.

## [0.97.1] - 2026-12-27

Agent version: 0.93.0, Bastion Connect: 1.17.2 (both unchanged).

### Added
- **Search templates**: Wherever you choose a template there is now a search field. This covers new check packages, new assignments, the templates for AI commands, the ready-made templates for OPNsense and MikroTik and the page "Templates".
- You can type several words in any order, and umlauts do not matter. For AI commands the search also covers the script, the operating system and "Read only" or "Changes something".
- "Select all" in the templates for AI commands only takes what the search currently shows. Anything you ticked before stays ticked.
- **API and MCP server**: "list_templates" has the new parameter "q" for searching.

### Changed
- Choosing the sensor for a new check and the list of AI commands search the same way: several words, umlauts do not matter.
- When you apply a template to several firewalls or routers, the list of templates can always be searched, also by description. Until now this only worked from eight templates on and only by name.

### Fixed
- In the English interface the names of the ready-made templates for OPNsense and MikroTik were in German.

## [0.97.0] - 2026-12-27

Agent version: 0.93.0, Bastion Connect: 1.17.2 (both unchanged).

### Added
- **Settings reorganized**: Instead of one long list there are seven groups: "General", "Security & access", "Monitoring", "Network", "Devices & agent", "Remote & chat" and "System". Only one of them is open in the menu on the left.
- **Overview**: The settings start with one tile per group. Above them you see what is waiting for you, for example a new Bastion version or an agent you need to release. A yellow dot in the menu shows the place.
- **Search in the settings**: The field at the top right finds every single setting, shows its value and jumps straight to it.
- The path to the open page is shown at the top, for example "Settings › Monitoring › Vulnerabilities". On a phone you choose the page from a selection field.

### Changed
- **Combined**: Language and time zone are on one page, "Language & time". The page "General" is gone.
- **New page "Inventory & queued actions"**: inventory, public IP, queued actions and reinstalled agents.
- **New page "Vulnerabilities"**: loading the CVE data and scans, previously under "Data".
- **Renamed**: "Monitoring" is now "Outages & status", "Assignments" is now "Global exceptions" and "Network" is now "Categories & ports".
- Old links and bookmarks lead to the new place. Permissions as well as the addresses and names of the functions in the API and the MCP server stay the same.

### Fixed
- **Search**: "kennwort" now also finds "Admin-Kennwörter". Umlauts no longer matter when searching for settings.
- **Search in English**: The results showed "AN" and "AUS" in German, now they say "ON" and "OFF".

## [0.96.1] - 2026-12-27

Agent version: 0.93.0, Bastion Connect: 1.17.2 (both unchanged).

### Changed
- **SNMP-MIBs**: All manufacturer groups are collapsed at first. The browser remembers which ones you expand. When you filter or sort, all matches are still visible.
- The "Select all" checkbox there only selects MIBs in expanded groups. This way you do not delete anything that is not visible.

## [0.96.0] - 2026-12-27

Agent version: 0.93.0 (new), Bastion Connect: 1.17.2 (unchanged). AI commands only run on a device once agent 0.93.0 is installed there.

### Added
- **AI commands** (under "Automation"): ready-made scripts for Windows, Linux and macOS. If an AI program such as Claude gets stuck with the API and the MCP server, it runs a command on the device and continues with the output. You can start them yourself from the "…" menu of the device or insert them into the shell. 21 templates are included, for example system overview, errors of the last 24 hours and open ports.
- **AI permission**: An AI program only sees commands that you have released. None is released by default, and the switch only exists in the user interface. If an AI program changes a command, the permission is gone again.
- **"Read only" and "Changes something"**: Released commands marked "Read only" run right away. For "Changes something" the AI program first shows a plan with the whole script and needs your yes, even if "changes without a plan" is switched on.
- **Scripts written by the AI**: If no command fits, an AI program can suggest a script of its own. You see all of it, and it only runs after your yes.
- Every run appears in the activity feed with its script and output. You set for how long under "Data & retention" (default: 90 days).
- **MIBs by manufacturer**: Under Settings → "SNMP-MIBs" the files are grouped by manufacturer, and every group can be collapsed. If Bastion does not recognize the manufacturer or gets it wrong, you choose it yourself or create a category of your own, also for several files at once.
- **Background color in the branding**: Besides the accent color you can now set the background, separately for the dark and the light design. Bastion calculates matching cards, sidebar, lines and text. This applies to the web interface and the sign-in page, the window on the device keeps its background.
- **API and MCP server**: new functions for AI commands, MIB categories and the background color, plus the tools `list_ai_commands` and `run_command` in the MCP server.

### Changed
- **Restart only for connected devices**: A device that is offline can no longer be restarted, neither through the multiple selection nor through the API or the MCP server. Until now Bastion queued the restart and ran it later. Bastion cancels restarts that are already queued during the update. Scheduled restarts with a fixed time stay as they are.
- The deadline for queued restarts under Settings → "General" is therefore gone.
- **Inventory**: If a part has only just become due, it now says "Runs shortly". "Overdue" only appears if something really did not happen.

### Fixed
- **Maintenance → "Updates"**: CVE and DB-IP, GeoNames kept showing the old state after loading. The table now shows the current one.

### Security
- Three new permissions: "Run AI commands", "Scripts written by the AI" and "Manage AI commands". After the update only full access has them. The scripts run as SYSTEM or root.
- Only released commands marked "Read only" run through the REST API. Everything else needs a plan in the MCP server.
- Whether an AI program really asks before running something depends on the program if it does not support questions from Bastion. So do not allow the tool `execute_change` permanently there.

## [0.95.2] - 2026-12-27

Agent version: 0.92.1, Bastion Connect: 1.17.2 (both unchanged).

### Added
- **Your own name for connected AI programs**: On the page "Allow access to Bastion?" you can give the connection a name, for example "Claude on the laptop". The name of the program is suggested. You can change it later with the pencil under "Connected programs". It also appears in the activity feed. The program and the address that gets the access stay visible next to it.
- **API and MCP server**: The function `rename_ai_program` renames a connection. A program cannot rename itself.

### Fixed
- An AI program that signs in with an addition to the address, such as `/mcp?v=2`, is no longer refused.

## [0.95.1] - 2026-12-27

Agent version: 0.92.1, Bastion Connect: 1.17.2 (both unchanged).

### Changed
- The `openapi.json` is now indented and can be read directly in the browser, even without the "Pretty-print" checkbox.

### Fixed
- **Changes without a plan**: Some AI programs remember the list of tools from the first time they connect. If you switched this on afterwards, the tool `change` did not show up there. It is now always in the list and refuses as long as the switch is off. If it is still missing after the update, connect the program again and switch on "changes without a plan" there once more.

## [0.95.0] - 2026-12-27

Agent version: 0.92.1, Bastion Connect: 1.17.2 (both unchanged).

### Added
- **Connect AI programs through the Bastion sign-in (OAuth)**: You only enter the address in the program. Bastion opens, you sign in with 2FA as usual, choose a role and click "Allow". You no longer need an API key for this. This also makes it possible to connect ChatGPT in the browser.
- **Connected programs** under Settings → "API & MCP": The list shows who connected which program with which role and when it was last used. Disconnecting takes effect immediately.
- Under "Who may connect" you can switch off the sign-in for programs or allow further addresses. Claude, ChatGPT, Gemini and programs on your own PC are allowed from the start.
- **Allow changes without a plan**: Under "API & MCP" you can set for each API key and each connected program that an AI assistant makes single changes right away, such as creating a check, acknowledging an alarm or writing a note. This is off by default. Deleting, actions on devices, messages, permissions, settings and changes to many devices still need a plan.
- **Emergency sheet as PDF** under Settings → "Maintenance": It explains step by step how Bastion comes back on a new server after a total failure. It also shows the details of your server, the latest backups and lines to write down where you keep the backup and its password. It contains no passwords, keys or tokens.

### Changed
- The guide under "API & MCP" now also covers ChatGPT and Gemini in the browser. According to Google, Gemini only offers custom servers in the US, in English and with a personal account so far.
- API keys keep working as before, also for assistants that are already connected.

### Fixed
- **First-time setup**: In the list of time zones, the entries looked like buttons and the selected one was hard to read.

### Security
- A program may never do more than the person who agreed. If they lose a permission, the program loses it too. Only people with the permission "Manage API keys" can agree.
- A program loses access when the person is disabled or gets a new password, and after 30 days without use. If someone uses an old access again, Bastion disconnects the program.
- Changes without a plan can only be allowed in the user interface, never via MCP or the API. Even then, checks with a stored password and, for example, tags that an assignment depends on need a plan.
- The access is only valid for the MCP server, not for the REST API. Made-up access tokens count towards the automatic block like failed sign-ins.

## [0.94.0] - 2026-12-27

Agent version: 0.92.1, Bastion Connect: 1.17.2 (both unchanged).

### Added
- **MCP server**: AI assistants such as Claude can now work with Bastion, for example look up devices and alarms, track down problems or change settings. The address is `/mcp`, they sign in with an API key. Settings → "API & MCP" explains how to connect Claude, ChatGPT on the PC, Gemini CLI, Mistral, Perplexity, Copilot, Cursor, LM Studio, Open WebUI, n8n and other programs. It also lists what the MCP server cannot do.
- **Changes as a plan first**: If an assistant wants to change something, Bastion checks it first and shows which devices and customers it affects and which values change. It is carried out in a second step, after you say yes. A plan is valid once and for at most 30 minutes. If someone has changed the values in the meantime, Bastion does not carry it out.

### Changed
- In the settings, the entry "API" is now called "API & MCP".
- An API key in the `Authorization` header now also works without "Bearer" in front.
- **Swagger**: All entries are expanded from the start.
- Swagger now shows correctly that some parameters expect an object, such as the plan of a scheduled task.

### Fixed
- **Offline alarms did not work while a device behind a failed router or host still had a recent alarm.** The evaluation then stopped for all customers, offline alarms were neither raised nor closed. This affects versions from 0.83.0 on.
- **API and MCP, devices with a program**: Without the publisher, an empty list came back, as if the program were not installed anywhere. Now all devices with this program are returned. The same applies to the details of a program on a device.

### Security
- The assistant can only do what the role of its key allows. It never gets stored passwords, BitLocker keys or tokens, and it can neither create nor change API keys. Passwords you enter appear only as dots in the plan.
- Bastion tells the assistant that texts from devices and customers are data, not instructions.

## [0.93.0] - 2026-12-26

Agent version: 0.92.1, Bastion Connect: 1.17.2 (both unchanged).

### Added
- **API**: Almost everything the web interface can do now also works from scripts and programs such as n8n or Home Assistant, with 664 functions under `/api/v1`. This covers devices, network devices, MikroTik, OPNsense, customers, checks, assignments, alarms, inventory, updates, vulnerabilities, messages, users and settings. The same permissions, customer limits and checks apply as in the web interface.
- **Swagger**: `/api/docs` lists all functions with their parameters to read and try out, with a search, in German and English. The description for other programs is at `/api/v1/openapi.json`.
- **API keys** under Settings → "API": Every key gets a role and, if you like, an expiry date, allowed addresses, time windows and a pause. The list shows when and from where it was last used. Revoking takes effect immediately. What a key does appears under its name in the activity feed.
- Showing a key again requires your own password and second factor, or a passkey.
- New permission "Manage API keys". After the update only full access includes it.

### Security
- The API never hands out stored passwords, BitLocker keys or tokens, not even to a key with all permissions. What else the API cannot do, such as remote access and the terminal, is listed with the reason under Settings → "API".
- A key can never do more than the person who creates it. Wrong keys count towards the automatic block like failed sign-ins. Each key may make 300 requests per minute.

## [0.92.0] - 2026-12-26

Agent version: 0.92.1, Bastion Connect: 1.17.2 (unchanged). All agents update themselves. "Server hardware" sensor: 1.2.0.

### Added
- **Server hardware, certificate of the card**: The check remembers the certificate of the iLO, iDRAC or iRMC the first time. If the card later shows a different one, Bastion no longer signs in there and raises an alarm. The check then shows the previous and the new certificate, and one click on "Confirm new certificate" continues. A fingerprint entered by hand applies as before.
- **Old entry after a reinstallation, now also without a serial number**: VMs, containers (LXC) and devices such as the Raspberry Pi also get their old entry back automatically. Instead of the serial number, the machine's identifier counts there, together with the MAC address. The other conditions remain: same customer, exactly one matching old entry, and that one is offline. Linux devices without an identifier in the BIOS must have been online once with agent 0.92.0 for this. Docker containers keep the "Take over" suggestion.

- **Server hardware as a list**: The check result shows every component and every reading in a row of its own, with the status on the left and the value on the right, plus model and serial number. Whatever needs attention comes first. Drives, memory modules and processors are listed one by one.
- **Right-click on a check** opens a menu with all actions of the row, on the device, under "Alarms" and in the overview of all checks.
- **Middle mouse button** does the same as Ctrl and left click everywhere. Rows that open a window, such as checks and alarms, open in a new tab with it.

### Changed
- Clicking the message of a check opens the check result, just like clicking an empty spot in the row. The full message is there and in the menu.
- When a limit triggers the alarm, "Server hardware" names the component, the value and the limit. Until now, "Everything OK" could appear next to "Critical".

### Fixed
- "Server hardware" listed drives and RAID volumes of HPE servers twice when the card reports them in two ways.
- If an HPE card reports 0 % remaining life for a drive, the check compares it with a second source. If the drive is not considered worn there, no alarm is raised, and without a second source it is only a warning.
- When removing the Windows agent, a red message about a missing scheduled task appeared although everything was fine.
- After taking over an old entry, the intended reconnection was listed as a warning in the agent log.

## [0.91.0] - 2026-12-26

Agent version: 0.91.1, Bastion Connect: 1.17.2 (both unchanged).

### Added
- **Old entry after a reinstallation**: If the agent is uninstalled and installed again, the device automatically gets its old entry back with notes, tags and history. This only happens if serial number and MAC address match, both entries belong to the same customer and exactly one old entry fits that is offline. Otherwise the device page still offers "Take over", for example for VMs without their own serial number.
- Every automatic takeover is listed in the activity feed. You can turn it off under Settings → "General".

### Changed
- MAC addresses that VMware and VPN programs assign identically on every device no longer count when recognizing a device.

### Fixed
- The page of an OPNsense stayed empty if the address had a word like "constructor" after the #. Unknown sections now open the overview.

## [0.90.0] - 2026-12-26

Agent version: 0.91.1, Bastion Connect: 1.17.2 (both unchanged).

### Changed
- **The start page is the cockpit**: After signing in and at the address of Bastion without anything added, the cockpit appears. Anyone who may not see devices still lands on the first page available to them.
- **Device list at `/devices`**: It now has its own address, until now `/devices` led to an error page. Old bookmarks with filters still lead to the device list.

## [0.89.1] - 2026-12-26

Agent version: 0.91.1, Bastion Connect: 1.17.2 (unchanged). All agents update themselves, the changes in it only affect Windows.

### Changed
- **Install software**: A click anywhere on a result opens the installation, no longer just the arrow on the right. This applies to all package sources.

### Fixed
- **Install software** showed a program that had been removed on the device as installed for up to 12 hours, and “Install” was missing. On Windows the agent now notices when a program is added or removed and reads the list again. Open results update by themselves.
- If a program was no longer there, Bastion pointed to the Microsoft Store when updating. It now says that the program has probably been removed.
- **Installation errors**: Bastion now names a parameter rejected by Winget (0x8A150002) and a reinstallation of a program that is missing, instead of “Cause not recognized”, also for older entries.
- If the Windows time service was not running, the agent considered the inventory incomplete and collected it again up to three times.
- If Windows does not answer the query for services, the error code is in the agent log and the agent asks again soon.
- When Windows shut down, the guard part of the agent wrote a warning and an error to the log. If the event log has already ended, this no longer affects the agent.
- After a hard kill, the message in the agent log ended with “(null)”.

## [0.89.0] - 2026-12-26

Agent version: 0.91.0, Bastion Connect: 1.17.2 (both unchanged). Bastion extends the database on the first start.

**Before you update:**
- After 10 failed sign-ins within an hour, Bastion now blocks the address for one hour. The local network is exempt. You can change this or switch it off under Settings → “Access”.
- Other pages may only show Bastion in a frame (iframe) if they are listed under Settings → “Sign-in”.

### Added
- **Access by country**: Under Settings → “Access” you choose which countries may open the web interface, or which are blocked. Agents are always exempt.
- **Allow list** for addresses, networks and hostnames, including DynDNS. It is an exception from the country rule and automatic blocking. A switch lets Bastion admit only addresses from the list.
- **Block list**: Block addresses and networks by hand, for a time or permanently. After too many failed attempts Bastion blocks an address by itself; number, period and duration are configurable.
- **Account lockout**: You set after how many failed attempts an account is locked and for how long, including until it is unlocked by hand.
- **Password rules**: minimum length, uppercase and lowercase letters, digits and special characters.
- **Sign-ins** next to “Users”: every sign-in and failed attempt with address, country and browser. You can confirm failed attempts and block addresses right there. The sidebar shows how many are open. Your own last ten are under “My account”.
- **Notifications** via Telegram, email or webhook when someone fails to sign in or gets locked out. Bastion groups several failed attempts and reports locks immediately.
- **Require 2FA for new users only** as a third option besides “nobody” and “everyone”.
- **Reverse proxy**: Bastion notices a proxy in front of it that it does not trust yet and adds it at the press of a button. `BASTION_TRUSTED_PROXIES` still applies.
- **Public address for passkeys**, so the same passkey works under several names.
- **Country database**: schedule at a fixed interval or at a time on chosen weekdays, plus “Load now”. It also applies to the world map.

### Changed
- **Guard on the device**: interventions older than 7 days are listed only under “Earlier interventions”. They stay in the activity feed.

### Security
- When an address is blocked, its open sessions end immediately.
- Bastion does not save a rule that would lock you out yourself. The emergency exit is `BASTION_ACCESS_RULES=off`.
- Passwords and tokens for notifications are stored encrypted in the database.

## [0.88.0] - 2026-12-26

Agent version: 0.91.0, Bastion Connect: 1.17.2 (unchanged). Bastion extends the database on the first start.

**Before you update:**
- Linux, macOS, FreeBSD and NAS can load sensors individually only from agent 0.91.0. This one agent update is therefore still required.

### Added
- **Load sensors individually on all systems**: Linux, macOS, FreeBSD and NAS now receive new sensors and new versions without an agent update, as Windows already did. There is nothing to configure.
- The agent checks for itself whether this works on its device. If disk space or memory is missing, or the device does not allow downloaded programs, it keeps measuring with its built-in version. If there is none, the check shows “Not available” and gives the reason.
- Settings → “Sensors & checks” shows for every device whether it has the new version and, if not, why.

### Fixed
- Under Settings → “Sensors & checks”, sensors that the server evaluates itself were listed on the devices as “Being distributed” forever. They are no longer listed there.

### Security
- A downloaded sensor is still signed by the publisher and by your own server. It runs as a separate program next to the agent. If it crashes, the agent keeps measuring the other checks.

## [0.87.0] - 2026-12-26

Agent version: 0.90.0, Bastion Connect: 1.17.2 (both unchanged).

### Changed
- **Updates on the device are now separate**: Instead of "Available", the "Updates" tab now has two views. "Windows" contains everything from Windows Update, including drivers and Defender. "Programs" contains updates through Winget, Microsoft 365 / Office and other package sources. Each view has its own count, selection and "Install all". "Install all" under Windows does not touch any programs, and vice versa.
- **Programs** have their own table with source, installed version and new version.
- **Linux and Mac**: On Linux the first view is called "System", and "Programs" lists Snap and Flatpak. On a Mac, macOS updates are now under "macOS" instead of "Other sources", and Homebrew is under "Programs". If a device has no programs that update individually, that view is not shown.
- **History**: A new "Source" column shows whether an update came from Windows Update, Winget or another source.
- **Device list**: The hint for the number in the "Updates" column now separates system and applications on Linux and Mac as well.

### Fixed
- **Wrong size for Windows updates**: Windows only reports an upper limit, more than 90 GB for cumulative updates and more than 1 GB for Defender definitions. Bastion no longer shows such values, and the others are marked "max.". This applies to the device and to the customer page.
- Version numbers next to an update are no longer shown in capital letters.

## [0.86.0] - 2026-12-26

Agent version: 0.90.0, Bastion Connect: 1.17.2 (unchanged).

**Before you update:**
- On Windows, the new sensor already works with agent 0.87.0. Linux, macOS, FreeBSD and NAS need agent 0.90.0.

### Added
- **“Server hardware” sensor**: Queries a server's remote management card for power supplies, fans, temperatures, drives, RAID, memory, processors, overall health and the hardware log. Works with HPE iLO, Dell iDRAC, Fujitsu iRMC, Lenovo XClarity, IBM IMM, Supermicro and other cards. Bastion only reads and changes nothing.
- **Four ways to reach the card**: Redfish, the proprietary interface of iLO 2 to 4, IPMI 2.0 and SNMP v1, v2c and v3. “Automatic” uses the first one the card responds to.
- Inlet temperature, power consumption, fastest fan and remaining SSD life are recorded over time. Inlet temperature, power consumption and remaining life have their own thresholds.
- Individual components and whole areas can be excluded from alerts, for example a power supply bay left empty on purpose.
- **Template** “Remote management card (iLO, iDRAC, iRMC)” for check packages. If the card is set up as a network device, the address stays empty and one package covers many cards.
- **Passwords in checks**: Sensors can now have password fields. Bastion stores them encrypted and does not show them again, not even in the change history, in templates or in drafts. If the address in the check changes, the password has to be entered again.
- The dialog hides fields of a check that do not apply to the selected query method.

### Fixed
- Linux, macOS, FreeBSD and NAS devices did not receive a changed check if the device was switched off at the time or the server restarted afterwards. Bastion now sends them their checks at every sign-in, as it already did on Windows.

## [0.85.0] - 2026-12-26

Agent version: 0.89.0, Bastion Connect: 1.17.2 (unchanged). Bastion extends the database on the first start.

**Before you update:**
- Bastion can now change OPNsense firewalls. This requires OPNsense version 24.7 or later and agent 0.89.0 or later on the firewall. Try it first on a firewall that you can also reach on site.
- After the update, the new right "Change OPNsense" is only included in full access.

### Added
- **View, configure and maintain OPNsense firewalls**, under "OPNsense" in the sidebar and on the device. Everything goes through the agent on the firewall; Bastion does not need access to its web interface.
  - **View and change**: rules, aliases, port forwardings, outbound NAT, 1:1 NAT, routes, gateways, VLANs, virtual addresses, DHCP and DNS (Kea, Dnsmasq, Unbound), WireGuard, bandwidth and the guest portal. You can create, change, switch on and off, move and delete entries. OpenVPN and IPsec can be viewed and switched, rules from the old view of OPNsense can be switched and deleted.
  - **Backup and revert**: Bastion backs up the settings before every change. If the firewall is no longer reachable afterwards, it reverts the change by itself. If you like, it only keeps a change once you confirm it.
  - **Backups** can be compared, downloaded and restored.
  - Apply **templates** with placeholders to many firewalls. Bastion comes with five, including a blocklist of known attackers and encrypted DNS.
  - **Updates** for several firewalls in waves, also to the next major version. Afterwards Bastion checks whether they are really installed. After an error the job stops.
  - **Traffic per device**: who transfers how much, with what and where to. Off until you switch it on.
  - Create and print **vouchers** for the guest portal, sign out guests.

### Changed
- You now restore **backups of an OPNsense firewall** in Bastion. For pfSense this is still only possible on the firewall itself.

## [0.84.3] - 2026-12-26

Agent version: 0.88.1, Bastion Connect: 1.17.2 (both unchanged).

### Changed
- **Taking inventory**: After the click, the status first reads "Requested". "Running" only appears once the agent has reported that it has started. This applies to the "Agent status" tile, the tabs and the BitLocker window, on all systems and without an agent update. Agents before 0.61.3 do not report the start, so "Requested" stays there until the inventory arrives.
- If the agent does not start within two minutes or the device goes offline in the meantime, the waiting ends with a message that states the reason.

## [0.84.2] - 2026-12-26

Agent version: 0.88.1, Bastion Connect: 1.17.2 (both unchanged).

### Fixed
- **Installation errors** now also disappear on their own when you install, update or remove the program directly on the device. For this, Bastion compares open errors with the installed software on every full inventory, including errors that already exist. An error that does not clearly match one program stays.

## [0.84.1] - 2026-12-26

Agent version: 0.88.1, Bastion Connect: 1.17.2 (unchanged).

### Fixed
- **"Agent impaired" although the connection is up**: On Linux, Mac, NAS, firewalls and routers, earlier connection drops were treated as still ongoing. Once the agent's report arrives they now count as settled, as they already did on Windows. This takes effect right after the server update, with older agents too.
- **Number of errors on the same card**: For these devices, "/ 60 min" showed the errors of 24 hours. From agent 0.88.1 only the last hour counts; with older agents the addition is left out.
- **Severe errors** of these agents, such as failed agent updates, show up as "Agent disrupted" again, and every error names its area instead of just "Agent".
- **After a manual inventory**, every message on the card that does not occur again is gone and the card shows "Agent OK". Whatever still persists stays, such as a failed agent update. The agent log keeps everything. Applies to all systems from agent 0.88.1.
- Anything the inventory could not read once disappears on Linux, Mac, NAS, firewalls and routers too as soon as it works again.

## [0.84.0] - 2026-12-26

Agent version: 0.88.0, Bastion Connect: 1.17.2 (unchanged). Bastion extends the database on the first start.

**Before you update:**
- The guard, and monitor buttons that appear during a session, need agent version 0.88.0 on the device.
- If you stop the agent on the device, the guard starts it again after about five minutes. If it should stay off, pause the guard in Bastion first.

### Added
- **Guard for the agent**: if the agent is not running or has stopped working, it is restarted, on all systems.
  - **Windows**: a second service “Bastion Agent Wächter” watches the agent. A scheduled task starts the guard every five minutes in case it is not running either. It leaves a disabled service alone.
  - **Linux, Mac, NAS devices, firewalls and routers**: the scheduler of the system checks every five minutes whether the agent is running. On Linux this is cron or, where it is missing, a systemd timer.
  - **On the device**, the “Agent status” card shows whether the guard is watching, and when and why it intervened, if possible also what stopped the agent. Every intervention appears in the activity feed.
  - **Pause** it for an hour up to permanently on the same card and in the device menu. It does not intervene during updates and when uninstalling.
  - Existing devices get it with the agent update, and it is removed when you uninstall the agent.
- **Remote control with several monitors**: every monitor has its own button in the bar, plus “All”. If a monitor is plugged in or unplugged during the session, its button appears or disappears by itself. If the monitor being shown goes away, the picture jumps to the main monitor.

### Fixed
- **QNAP**: QTS stopped and disabled the agent by itself because it was listed in the App Center without a signature from QNAP. The agent no longer registers there and removes the existing entry. After a restart of the NAS the scheduler starts it, which takes up to five minutes.

## [0.83.0] - 2026-12-26

Agent version: 0.87.0, Bastion Connect: 1.17.2 (unchanged). Bastion extends the database on the first start.

**Before you update:**
- Network devices are queried by a device with an agent. SSH, REST, NetFlow and the new checks need agent version 0.87.0 on it.
- The new permissions “Change MikroTik” and “MikroTik: commands, scripts and users” are only included in full access after the update.
- Bastion can now change MikroTik routers. Try it first on a router you can also reach on site.

### Added
- **MikroTik routers**: view, configure and maintain them under “MikroTik” in the sidebar and on the device. Bastion reads RouterOS 6 and 7 via REST (from 7.1), SSH and SNMP, individually or at the same time.
  - **View**: interfaces, bridge and VLANs, PoE, IP addresses, routes, DHCP, DNS, firewall and NAT, bandwidth, WireGuard, IPsec and dial-in, Wi-Fi, guest portal, users, scripts, schedules, certificates and log.
  - **Change**: create, edit, turn on and off, move and delete entries. Bastion makes a backup first. If the router is no longer reachable after the change, it reverts it by itself after 5 minutes. Every change asks for confirmation and appears in the activity feed.
  - **Backups**: every day and before every change, if something has changed, with a comparison of two states, download and restore.
  - **Updates** for several routers in waves: first one, then more and more. After an error the job stops.
  - **Templates** with placeholders can be applied to many routers. Five are built in, including basic firewall protection and a guest portal.
  - **Set up new routers**: Bastion creates its own user on the router, turns on REST with a certificate and adds the router. It finds other MikroTik devices on the network through the routers’ neighbours.
  - **Wireless**: channels of all routers compared, nearby networks and devices with a weak signal.
  - **Traffic per device** via NetFlow: who transfers how much, with what and where to. Off until you turn it on.
  - **Vouchers** for the guest portal can be created and printed.
  - **Tools**: ping, traceroute, wake devices, turn PoE off and on, restart and your own commands.
- **Monitor network devices over SSH**: Bastion now also reads switches, firewalls, routers and NAS devices without an agent over SSH, instead of or in addition to SNMP. Tick “SSH” when adding the device and sign in with a password or a private key.
  - Linux and FreeBSD (including OpenWrt, UniFi, NAS and OPNsense), Cisco, Arista, HP and Aruba, Huawei, Juniper and Fortinet are recognized.
  - Depending on the device, Bastion shows model, version, serial number, load, temperature, fans, power supplies, volumes, interfaces and traffic. The checks for network devices use these values.
  - Bastion remembers the SSH key of the device at the first sign-in. If the device later presents a different one, Bastion stops signing in until you accept the new key on the device page.
  - Outdated encryption methods can be allowed per device for older equipment.
- **Home Assistant**: New “Bastion Agent” app for Home Assistant OS. “Install agent”, “Home Assistant” lists everything you need to copy, and you do not have to open any ports. Bastion shows versions, apps, backups and notices, installs updates for Home Assistant and its apps, starts backups and apps, reads logs and restarts the device. Before every update of Home Assistant Core or an app, the agent creates a backup.
- **20 new sensors for checks**, until now there was only ping:
  - **Network**: network interface, line quality, internet access, VPN tunnel, DNS server, DHCP server, IP conflicts, switch, devices on the ports, Wi-Fi access point and biggest consumers.
  - **Devices**: device condition, storage and disks with a forecast, UPS, printer, firmware with known vulnerabilities and security.
  - **Services**: service and port, certificate and open ports from outside. Only the device’s own public address is checked.
  - “Network interface” reports errors, dropped packets, outages, a different speed, high load, data volumes and unusually high or low traffic, for network devices with and without an agent. The check learns what is usual in the first days.
  - If a device does not support something, the check shows “Not available” instead of an error.
- **Network traffic and interfaces** are also shown for “Network device with agent”, with a history as for devices without an agent.
- **Templates for check packages**: when creating one, choose for example “MikroTik router”, “NAS” or “UPS” and then adjust the checks. Under “Templates” you can create, change and delete your own templates for check packages and assignments, including the built-in ones.
- **Dependencies**: if a router or switch fails, only it raises an alarm, the devices behind it stay quiet. Bastion recognizes what a device depends on, and you can change it on the “Monitoring” card.
- **Regular maintenance windows** for customers, sites and devices. Maintenance mode then turns on and off by itself.
- **Outage report** per site: outages of the internet connection with start, duration and availability, to copy, print or download as CSV for the provider.
- **VPN into the agent network**: the “All” button selects all networks at once.

### Changed
- **Install agent**: “For unattended runs” is ticked every time the dialog opens and can be cleared.
- **Permissions**: The event viewer permission also covers Home Assistant logs, and the permission to start backups also covers its backups. Starting and stopping apps needs the permission to control services. The permission to back up firewall settings also covers MikroTik backups.

### Fixed
- **Updates**: The tab stayed empty on OPNsense, Alpine and OpenWrt even though the agent had reported updates.
- **Software**: Values in the table were shifted by one column when the agent cannot install software on the device.

## [0.82.2] - 2026-12-25

Agent version: 0.86.2, Bastion Connect: 1.17.2 (unchanged). Bastion adjusts the database on the first start.

**Before you update:** The serial number, time zone, passed-through devices and CPU usage of virtual machines come from the agent. They are only correct once the device runs agent version 0.86.2.

### Changed
- **SNMP**: The Windows agent uses the library Lextm.SharpSnmpLib 13. Switches, printers and other devices are read as before.
- **Four categories**: Bastion distinguishes “Server”, “Workstation”, “Network device” and “Network device with agent” everywhere. OPNsense, NAS and routers with an agent get the new category automatically, and it can be chosen under “Change device type”.
  - Existing assignments keep applying to the same devices: the condition “Class is Server” becomes “Server or network device with agent” during the update. This also covers “If” branches in check packages and importing older files.
  - Custom fields, remote control permissions, the cockpit, the alert overview and the customer list show the category separately. For remote control it starts with the settings of the servers.
  - The class in assignments now also offers “is one of” and “is none of”.
- **Time zone**: The name of the zone, such as “Europe/Berlin”, is shown everywhere, also for Windows.
- **Buttons**: Usable buttons are clearly visible all over Bastion, with light text and a border. Only disabled ones are grey.
- **Virtual machines on Proxmox**: Passed-through network cards are listed by name under “Network”. Graphics cards, controllers and other passed-through devices have their own table.

### Fixed
- **Serial number on QNAP**: Bastion shows the serial number of the NAS.
- **Changing the time zone on Windows**: This failed for zones such as “Europe/Berlin”.
- **CPU usage in the window of a virtual machine**: On Proxmox it always showed 0.0 %.
- **Speed of network devices**: Some modems and routers report a fixed 10 or 100 Mbit/s over SNMP without measuring the port. Bastion shows “–” there instead of a wrong value and no longer discards faster traffic as a measuring error.
- **Agent for Linux, Mac and small devices**: If the server address is an IP address without a fingerprint, the certificate now has to be valid for that address.
- **File browser on Linux and Mac**: Copying and uploading no longer follow links in the target folder to other places, and “Read-only” no longer changes the target of a link.
- **Other sources**: Taking over a program now always requires the “Install software” permission.

## [0.82.1] - 2026-12-25

Agent version: 0.86.1, Bastion Connect: 1.17.2.

### Changed
- **Device type “Network device”**: OPNsense, pfSense, OpenWrt and NAS (Synology, QNAP, Unraid, TrueNAS and others) automatically count as network devices instead of servers as soon as they next report in. “Form factor” and “System type” show “Firewall”, “Router” or “NAS”.
  - “Network device” can also be chosen by hand under “Change device type”. Anything you have already set there stays.
  - For monitoring, remote access and assignments, a network device still counts as a server. An assignment to the class “Server” therefore keeps applying.
  - On the customer page and in the cockpit these devices count as network devices. They no longer count towards “Server availability”.
- **Up to 15 VPNs at the same time** on one PC, previously 8. From nine on, the list shows only name and address for each VPN.
- **Uninstall agent**: “Without a prompt on the device, for unattended runs” is always ticked when the dialog opens and can be unticked.

### Fixed
- **NAS shown as laptop**: Some NAS report a laptop chassis. Bastion no longer shows them as laptops, nor on the map or in the topology.
- **Private IP of firewalls and routers**: It showed the address of the internet connection. Now it shows the address and MAC address from the LAN, also in the device list. A public address never appears as a private one any more.
- **DNS servers**: If the device runs its own cache, such as 127.0.1.1 on a QNAP, Bastion shows the servers behind it. If they cannot be determined, it says “local service”.
- **Change computer name**: For servers, the hint about shares and backups that use the old name was missing.
- **Install and uninstall agent**: The operating system tiles react to clicks anywhere on the tile again, not only on the icon and text. The same goes for other selection tiles.
- **Selection fields**: In dialogs such as “Wake-on-LAN”, the text in the first selection field was highlighted on opening, for example in Safari.
- **Demo**: Updating the OPNsense shows the same warning as on real devices.

## [0.82.0] - 2026-12-25

Agent version: 0.86.0, Bastion Connect: 1.17.1 (unchanged). Bastion extends the database on the first start.

**Before you update:**
- **Back up Bastion first**, meaning the database and the data folder. This version replaces the agent on Linux and macOS.
- **No device switches by itself.** Linux and Mac devices wait for your approval under Settings → “Agent version”. Start with a test device of your own.
- **The new agent has not been tried on a Mac yet**, it has only been built. “Full Disk Access” under “Privacy & Security” probably applies to the old program only and has to be granted again afterwards.
- **The small agent has not run on pfSense, Synology, QNAP, Unraid or TrueNAS yet.** Installing and updating was checked on OPNsense 26.7 in a virtual machine and in containers with Alpine 3.18 and 3.22 and OpenWrt 24.10 and 25.12.
- For vulnerabilities in Alpine and FreeBSD the server loads data from `secdb.alpinelinux.org` and `vuxml.freebsd.org`.

### Added
- **New agent for Linux and macOS**: It is written in Go and consists of a single file of about 13 MB. It can do the same as the previous one. Windows keeps the existing agent.
  - A device keeps its ID, history and settings when switching. The switch runs as a normal, signed agent update.
  - You can approve it per device, through test devices or for all at once.
  - If the new agent does not report in, the previous one starts again by itself after ten minutes.
  - **Switching back** is also possible later, in the menu on the device's page. The device then stays on the previous agent until you switch it again.
- **Remote control of the screen as a separate part**: On Linux and macOS only devices with a graphical desktop get it, servers stay lean. If you install a desktop later, the agent notices this by itself and fetches the part, without a restart and without a new installation.
- **Small agent: updates and programs**. Bastion installs updates on OPNsense, FreeBSD, Alpine, OpenWrt, Unraid and TrueNAS. Searching, installing and removing programs works on OPNsense (plugins only), FreeBSD, Alpine and OpenWrt.
  - An OPNsense always updates as a whole, only at the press of a button and only after a confirmation. It restarts by itself afterwards if necessary. A new major version only starts on its own.
  - On OpenWrt only selected packages can be updated, because the router might no longer start after updating all packages.
  - Bastion does not remove what other packages or the system need, or only after asking.
  - Bastion still does not change any firewall rules. pfSense, Synology, QNAP and TrueNAS CORE only display updates.
- **Small agent: checks**. It measures checks itself, also for network devices.
- **Vulnerabilities for Alpine and FreeBSD**, including the packages of an OPNsense. They are compared with the advisories of the two projects.

### Fixed
- **SNMP**: Responses from devices are checked more strictly, for example community, user and authentication (library Lextm.SharpSnmpLib 12.5.12).
- **Agent window on Linux**: “Install updates” always said there were none. With the new agent this is no longer the case.
- **Vulnerabilities on Linux**: For system packages Bastion offers the matching update as soon as the new agent is running.
- **Installation with a wrong token**: On Linux and macOS the next attempt with the correct token could still report “token rejected”.

## [0.81.0] - 2026-12-25

Agent version: 0.85.0, Bastion Connect: 1.17.1 (unchanged). Bastion extends the database on the first start. Nothing changes in the agent for Windows, Linux and Mac, it only gets the new version number.

**Before you update:**
- **The new small agent has not been tried on many systems yet.** It was checked on OPNsense 26.7 and FreeBSD 14.5 in virtual machines and in containers with Alpine, OpenWrt, Gentoo and CentOS 6. It has not run on pfSense, Synology, QNAP, Unraid or TrueNAS, nor on ARM and MIPS devices. Start there with a device that is not critical.
- **New permission “Back up firewall settings”.** After the update only full access has it.
- **Bastion backs up the settings of every OPNsense and pfSense with an agent by itself**, after every change. They contain passwords and private keys and are stored encrypted in the database. You can turn this off on the device.
- Building the image takes a few minutes longer the first time and the image grows by about 50 MB.

### Added
- **Small agent for devices the existing one does not run on**: OPNsense, pfSense and FreeBSD, NAS from Synology, QNAP, Unraid and TrueNAS, routers with OpenWrt, Alpine and other Linux systems without systemd, old releases from kernel 3.2, 32-bit systems and older Raspberry Pi models. It is a single file of about 10 MB. “Install agent” shows the command under “OPNsense, NAS and others”, also for uninstalling.
  - Included: online and offline status, inventory, task manager, services, software, pending updates, users, shell, file browser, messages to open consoles, restart, agent log and signed agent updates with a fallback to the old version.
  - Plus everything around connections: VPN to the device and into its network including further networks and names, SSH, RDP, “URL in the agent's network”, network scan, SNMP, TR-064, Wake-on-LAN and speed test.
  - Bastion does not offer what a system cannot do, or it states the reason. Checks, the search for vulnerabilities, installing programs and installing updates are still missing, as is remote control of the screen.
- **OPNsense and pfSense**: The “System” tab shows the version and available updates, interfaces, gateways with response time and packet loss, VPN tunnels (WireGuard, OpenVPN and IPsec), plugins and who changed what and when. Bastion only reads here and does not change any rules. The search for updates leaves the firewall unchanged too, it runs in a copy of the package database.
- **Backup of the firewall settings**: “Configuration changes” lists the last 50 versions for download, created automatically or with “Back up now”.
- **VPN through firewalls and routers**: On OPNsense, pfSense and OpenWrt you select every network individually when connecting. The network towards the internet is not offered, and without a selection no connection is made.
- **FreeBSD** is a separate operating system in the infrastructure filter.
- The demo now contains an OPNsense.

### Fixed
- **Demo**: Three devices had a registration date in the future, so their availability stayed empty.

## [0.80.1] - 2026-12-25

Agent version: 0.84.0, Bastion Connect: 1.17.1 (both unchanged).

### Fixed
- **Server crashed while loading vulnerabilities**: This affected the first import of the complete CVE.org data set, so a newly installed server or one that had not loaded anything for more than 20 days. The bug was introduced in 0.80.0.
  - This first import is also faster. One database query could take several minutes per block.
- **“Install software” reported “No package manager on this device” too early**: When opened for the first time, the notice appeared while the check was still running. Until there is a result, the dialog now only says that it is checking. This applies to Windows, Linux and macOS.
  - If the check fails, the dialog gives the reason instead of reporting a missing package manager.
  - During the first search after an agent restart, the last saved state is kept for offline devices.
- **“Updates” tab on the device**: While applications are being checked, it now says “Search running” instead of “Installation running”.
- **“Software” tab on the device**: The “Update” column no longer shows “Up to date” while the first check is still running.
- The percentage shown while importing vulnerabilities counted too fast.

## [0.80.0] - 2026-12-25

Agent version: 0.84.0, Bastion Connect: 1.17.1 (unchanged). Bastion extends the database on the first start. Everything that happens on the device needs agent 0.84.0. This applies to the queue, “Reinstall”, whole folders, further networks, live queries of individual cards, matching every minute and container detection.

**Before you update:**
- **Windows devices now download PowerShell 7 and ffmpeg from the internet**, from `github.com` and `release-assets.githubusercontent.com`. If these addresses are blocked at a site, the web service delivers them as before.
- **New versions of both are distributed automatically by default.** You can turn this off under Settings → “Agent version” → “Additional programs”.
- **The assignment field “Virtual machine” is now called “Virtual (VM or container)”** and includes containers. If it is set to “No” in an assignment, that assignment no longer matches containers.
- **Two new permissions: “Add further networks” and “Change commissioning”.** After the update only full access has them.

### Added
- **Queue for installations**: You can keep starting programs while one is already being installed, updated or uninstalled on the device. This applies everywhere, from “Updates” and “Software” on the device to “Pending software updates” and “Installation errors”. The tasks run one after the other on the device, even if you close the page or the agent restarts. An error does not stop the others, and nothing is queued twice.
  - The header of the device page shows how many installations are running and waiting. A click shows order, progress and output. Anything still waiting can be removed.
- **Check for other installations**: Before each start, the agent checks whether something else is being installed on the device, such as Windows Installer, Winget, Homebrew, apt or a setup. The task then waits, states the reason and starts by itself afterwards.
- **PowerShell 7 and ffmpeg directly from the publisher**: Devices download both from the internet first, which takes load off the web service. The agent always verifies checksum and signature. If it does not work, the web service steps in.
- **Updates for PowerShell 7 and ffmpeg** without a new image and without a new agent, under Settings → “Agent version” → “Additional programs”: check, distribute automatically or after release, test devices, order by assignment and withdraw, just like agents and sensors. A list shows which version each device has and where it came from. The update waits until a running remote session has ended.
- **“Status” column for the vulnerability sources** (Settings → “Data & retention”): It continuously shows which source is waiting, downloading, being imported or done, with percentage and step. This also applies to downloads in the background.
- **Detecting containers and virtual machines**: The agent recognizes by itself whether it runs in a container (LXC, Docker, Podman and others). Such devices now show “Container (LXC)” instead of “Physical device”, and VMs show the platform, such as “Virtual machine (QEMU/KVM)”. “Proxmox VE” is added once Bastion knows the matching host; the header then says “Container on …” or “VM on …”.
  - New are the assignment field “Container” and the filter “Container” in the infrastructure view.
- **Ctrl+A in all shells** selects the entire output, also available as “Select all” in the gear menu. In Linux and macOS shells it is Ctrl+Shift+A, because Ctrl+A jumps to the start of the line there.
- **Reinstall**: Programs can be reinstalled, for example when an update fails. This works under “Software” and “Updates” on the device, in “Pending software updates”, “Installation errors” and the vulnerabilities.
  - “Uninstall first” removes the old program and installs it from scratch. Where possible, the agent downloads the new package beforehand. If that fails, the old program stays unchanged.
  - “Install over it” keeps the program and only renews its files.
- **Cancel transfers** in the file browser, one by one or all at once, for uploads and downloads. The file on the device is only replaced once the new one has arrived completely.
- **Upload whole folders**, with the button or by dragging. If files already exist, Bastion asks once: skip or overwrite. Empty subfolders are only included when dragging, because the browser does not name them when you select a folder.
- **Sorting in all tables and in the file browser**: One click on the column name sorts ascending, another one descending, the third restores the normal order. The same choice is at the top of the column’s filter menu and matches the content, for example “Largest first” or “Newest first”. The order is part of the address and is kept when you reload or go back.
- **Snapshots as a tree** for Proxmox and Hyper-V, with “Now” at the point the machine is currently on. The list of VMs and containers shows the number, a click opens the tree.
- **Further networks** for “VPN to the agent network”: If a device can reach other networks as well, add them in the “VPN” menu under “Further networks”, several at once if you like. This works for customers, sites and devices. Lower levels use what is entered above and can switch off individual networks.
  - When connecting, you choose which networks the VPN includes. “Test” checks whether the device reaches a network and states the reason if it does not.
  - The networks also apply to SSH and RDP to other devices and can be selected in the network scan.
- **Button for live queries on the cards** Storage, General information, Network and Hardware and on every section of the “Hardware” tab. It only fetches this part from the device again and saves it.
- **“Show vulnerabilities” per customer and site**: Switched off, the vulnerabilities there are neither shown nor counted anywhere in Bastion. Scanning continues, once switched on the current state is there right away. A site follows the customer or has its own setting.
- **“Commissioning” section** for customers and sites: While “In setup”, no checks run there and there are no alarms, not even for new devices. “Arm” starts all checks, those switched off by hand stay off. New customers can be created “In setup” right away.
  - Assignments have the new field “Customer armed” for this.

### Changed
- **Containers no longer count as hardware of their own.** They no longer show their host’s hardware as their own and are left out of the total memory and the device age.
- **EUVD**: Bastion leaves more time between requests. If the source refuses, it waits 2, 5 and 15 minutes and continues at the same point. With every request it now also sends which format it accepts, because some firewalls reject requests without it with “error 403”.
- **Errors of a source** now show the time, the address and the beginning of the response, so you can see who refuses.
- **Which VM runs on which host**: Bastion now knows this within about a minute. Previously it only came with the next inventory. The agent only reports what has changed.
- **Homebrew in one tab**: “Install software” on the Mac now has a single tab instead of “Homebrew” and “Homebrew apps”. The search shows both, apps first. A label says whether it is an app or a program for the terminal, and you can filter by it.
- **Small drives** below 1 GB show their size in MB instead of “0.1 GB”.

### Fixed
- Windows Update reported an installation running at the same time as an unknown error (0x80240016). Bastion now explains it.

## [0.79.0] - 2026-12-25

Agent version: 0.83.0, Bastion Connect: 1.17.1 (both unchanged). Bastion extends the database on the first start.

**Before you update:** The two new vulnerability sources need outgoing HTTPS from the server to `epss.empiricalsecurity.com` and `euvdservices.enisa.europa.eu`. If they are blocked, everything else works as before and the source is listed with an error (Settings → “Data & retention”).

### Added
- **“Checks” column in the device list**: Coloured numbers show how many checks are at “Critical”, “Warning” and “OK”, for network devices as well. Hovering shows the names of the affected checks, a click opens the “Checks” tab. Acknowledged and snoozed alerts, checks without an alert and checks that have not run yet are shown in a grey number. There are also “Check status” quick filters, plus sorting and filtering in the column header. The column also appears if you chose your columns yourself, and it can be hidden.
- **Search this device**: A search field next to the tabs (key F) searches everything Bastion has stored for the device, even when it is offline: software, services, hardware, updates, users, network, firewall, checks, vulnerabilities and the areas under “System”. Results are grouped by area, a click jumps to the entry and highlights it. The search with Ctrl+K has the area “/thisdevice” for this. Passwords and BitLocker keys are never included.
- **Attack probability for vulnerabilities**: The values come from EPSS (FIRST.org) and say how likely a vulnerability is to be attacked within the next 30 days. They are available as a column per vulnerability, as the highest value per device and program, as a filter (from 1, 10 or 50 %) and for sorting.
- **EUVD as another source**: The vulnerability database of the EU agency ENISA steps in where NVD, CVE.org and Microsoft do not know a vulnerability yet or are unavailable. Each CVE is still listed only once. The EUVD ID with a link and the EU list of exploited vulnerabilities, which complements the one from CISA, come with it. As before, Bastion downloads lists and compares them itself, no information about your devices leaves the server.
- **Table height** under “My account”: Either a long list ends at the edge of the screen as before and scrolls within itself, or it shows as many entries at full length as you choose under “per page”, and the whole page scrolls. The column headers stay at the top.
- **Recycle bin for checks**: Deleted checks stay in the recycle bin without a time limit, with all their settings. You find it in the “Checks” tab of the device and the network device, where you restore them or delete them permanently, several at once if you like.
- **Settings → “Sensors & checks”** with two tabs. New is the list of all checks from packages, on devices and on network devices: where they run and with which status, to search, filter, edit, switch and delete. The recycle bin of all devices is there as well.
- **Switch in the list of assignments**: “Active” is now a switch, you no longer have to open the assignment for it.

### Changed
- **Acknowledged and snoozed alerts no longer count.** This applies to the “Critical” and “Warning” tiles, the numbers in the sidebar and the cockpit, the device list and the dot on the “Checks” tab. Once the snooze period is over and the problem is still there, the alert counts again.
- **The note is optional when snoozing.**
- **Checks from a package are only detached when you save.** “Detach from package and edit” now just opens the window. With “Cancel” the check stays in the package unchanged, only “Save and detach” separates it. “Only detach (without editing)” still takes effect at once.

### Fixed
- **“Edit” in the alerts** first opened the device page, where you had to click “Edit” again. Now the window opens at once and you stay with the alerts. The same goes for the cockpit.
- In narrow windows the buttons in the header of the device page squashed the name of the device.

## [0.78.0] - 2026-12-25

Agent version: 0.83.0, Bastion Connect: 1.17.1 (unchanged). Bastion extends the database on the first start. The new inventory areas, the computer name and the sensor version per device need agent 0.83.0.

**Before you update:**
- **Agents and sensors now update themselves by default.** This also applies to existing installations: after the update, agent 0.83.0 goes to all devices without your release. If you turned off “Install agent updates automatically” yourself before, it stays off. Both can be turned off separately under Settings → “Agent version” and “Sensors”. Uploaded packages still wait for you.
- **“Change computer name” is a new permission.** After the update only full access has it.

### Added
- **More in the inventory**, on the device and across all customers:
  - **Runtimes**: .NET, Java, Visual C++, PowerShell and Python with version and end of support.
  - **Program usage**: when an installed program was last started. Only the program and the last date are stored, not who used it.
  - **Battery**: remaining capacity and charge cycles.
  - **Device age**: estimated from processor and BIOS date, with “Replace soon” from 5 and “Replace” from 7 years.
  - **Secure Boot certificates**: whether the device already has the new certificates from 2023.
  - **Hardening**: User Account Control, old sign-in methods (NTLM, LLMNR), SMB signing and the ASR rules of Defender, each with a traffic light and an explanation.
  - **Audit policies**: what Windows records in the security log and which of it is recommended.
  - **Camera, microphone, location**: which apps may access them.
- **Compare two devices**: software, services and settings side by side, on request only the differences. Select two devices in the device list and choose “Compare”, or use the “…” menu on the device.
- **Change the computer name** in the “…” menu on the device: this changes the name in the operating system on Windows, Linux and macOS. The name in Bastion is separate from it. Bastion warns beforehand for domain members and servers whose services depend on the name, and blocks it for domain controllers, certification authorities, Exchange, failover clusters and Proxmox VE. A domain account is only passed on to the device and not stored.
- **Sensor updates like those of the agents** (Settings → “Sensors”): install automatically, order per assignment with waiting time and time of day, their own search interval, “Search now” and a list of which device has which version. The settings for agents and sensors are separate, the source on GitHub is shared.
- **“Custom” search interval and waiting time** for agents, sensors and extensions. Sensor versions can now be deleted too, like those of the agents.
- **All reasons for a restart**: move the mouse over “Restart pending” to see all reasons below each other, for example Windows update and files that are replaced on restart. This works on the device, in the device list, behind the cockpit tile and in the customer overview.
- **Delete global exceptions directly**: in an assignment and in a check package, each global exception now has a trash can, without going through the settings. The warning says that it is deleted everywhere and shows where devices are added as a result. It needs the same permission as in the settings.
- **“Customize” button for sensors** (Settings → “Sensors”): it opens the default values for new checks straight from the list. In the sensor window, “Change” is now also called “Customize”.

### Changed
- **More compact search settings** (“My account” → “Search”): the areas are in up to three columns instead of one long table. Both switches per area remain.

### Fixed
- The line about the preview list below the sensors stuck to the left edge of the card.

## [0.77.0] - 2026-12-25

Agent version: 0.82.0, Bastion Connect: 1.17.1 (both unchanged). The database does not change.

### Added
- **Global exceptions with two switches** under Settings → “Assignments”: for each exception you decide whether it applies to assignments, to check packages or to both. Both switches are on, also for existing exceptions, so nothing changes after the update. If both are off, it says “No effect”.
- **Change several global exceptions at once**: select them and turn the switches at the top on or off for all selected ones. If they differ, the switch sits in the middle.
- Before saving, Bastion still shows on which devices something changes, and the activity feed names the changed switches. Assignments and check packages list only those global exceptions under “Exceptions” that apply there.

## [0.76.2] - 2026-12-25

Agent version: 0.82.0, Bastion Connect: 1.17.1 (both unchanged). The database does not change. Bastion works as before, only faster.

### Changed
- **Pages open faster.** While the mouse rests on an entry of the sidebar or the administration menu, the browser already fetches the page. It is usually there when you click. This works in Chrome and Edge, other browsers load on click as before. Devices are left out, so that "Recently used" only lists what you really opened.
- **Less data**: pages, scripts and styles arrive compressed, the first visit needs about a third of the previous amount. The browser keeps scripts and styles until the next update instead of asking for them again.
- **No in-between pictures when changing pages**: the old page stays until the new one is complete. The sidebar no longer flickers and the badge on the chat no longer disappears for a moment.
- **Alerts** show the list right away without loading it afterwards.
- **Lists no longer load the inventory.** The device list, customers, sites, favorites, world map and the sidebar used to read software, services and hardware of every device from the database, although they show none of it. The cockpit reads the alerts once instead of twice.

## [0.76.1] - 2026-12-25

Agent version: 0.82.0, Bastion Connect: 1.17.1 (unchanged). On first start Bastion extends the database. Logs of failed installations, more than 50,000 SNMP values and recognizing VMs by their UUID need agent 0.82.0.

**Before you update:**
- **Global exceptions now also apply to check packages.** If there are already some under Settings → “Assignments”, those devices lose the checks from packages after the update. The global exceptions can be turned off per package.
- **Viewing the PostgreSQL log:** the `db` service in `docker-compose.yml` needs new lines (`command`) for this. If you use your own file, Bastion shows them on the page. The database container is recreated, the data stays.
- **Network devices with SNMP** now read all values by themselves, and the limit is set to 100,000 for existing ones too.

### Added
- **Global search in all areas**: new are check packages, checks, open alerts, VMs and containers, installation errors, vulnerabilities, services, tags, custom fields, installation tokens (label only), the Activity Feed and all pages. It never finds passwords, BitLocker keys or tokens.
  - **“/” shows the areas**, for example `/devices` or `/settings`. Choose with the arrow keys, Enter, Tab or the mouse; the search then covers only that area and shows more matches. `/devices till` also works in one go.
  - “My account” → “Search”: two switches per area, one for the normal search and one for the menu after “/”.
  - Software, services, inventory and Activity Feed are searched from three characters.
- **Favorites**: customers, devices, network devices, assignments and check packages have a star. Everything you starred is on the new “Favorites” page, and favorites come first in the search when matches are equally good. Every user has their own.
- **Device and VM linked**: if a device is a VM on one of your Proxmox or Hyper-V hosts, its header shows “VM on …” and leads straight there. On the host, “Go to device” leads back. Bastion recognizes it by MAC address or UUID, and you can also choose by hand.
- **“Installation errors” page**: what went wrong when installing, updating and uninstalling through Bastion, with an understandable cause, advice, the error code and the installer's log. Grouped by program, device or cause, with “Try again”. The “Cause and log” button is also on the device. Bastion hides passwords and license keys it recognizes.
- **Bastion and PostgreSQL logs** under Settings → “Maintenance”: live, with pause, scrolling back, search and download. They are kept for 30 days, at most 100 MB per log, both adjustable. The Docker socket is not needed.
- **Exceptions in check packages**: customers, sites, devices, assignments and tags can be excluded, per package or globally.
- **Preview list of sensors**: “New check” → “Preview” now lists 110 planned checks in 11 categories. Bastion fetches new versions of the list, signed, from GitHub without an update.
- **Own defaults per sensor** under Settings → “Sensors”: interval, thresholds and settings every new check starts with.
- **“Current alerts” cockpit card** across the full width, with its own filter per user.
- **Managing users**: change the user name and reset the password via “…”. Settings → “Sign-in” makes 2FA mandatory for everyone, individual users can be exempted.
- **Monitoring for clients and network devices too**: the “Monitor whether … goes offline” switch now exists on every device. It is on for servers and network devices and off for clients.
- **Pasting into the console of a VM**: Ctrl+V types the clipboard into the console, for Proxmox and Hyper-V. Ctrl+Shift+V sends the key combination itself.
- **Links to vendor MIBs** under Settings → “SNMP MIBs”. The network device shows which vendor's MIB is still missing.
- The connection window shows the version of Bastion Connect and, if it is old, the new setup.
- “Alerts” has an “Interval” column, and so do the checks on network devices. Clicking an alert shows the history with a “Go to device” button.

### Changed
- **Cockpit**: the “Faults” tile is gone. “Devices offline” replaces “Servers offline” and counts servers, network devices and monitored clients that are gone without notice. A click shows everything that is not online, including devices that were shut down or are in maintenance. “Open alerts” always opens the “Alerts” page.
- **Alerts**: several entries can be selected at once in the filter. “Last contact” exists for all monitored devices, for network devices only without a ping check.
- **SNMP**: Bastion reads all values at the configured interval and right after adding the device. The limit is now 100,000 values.
- **Preview for assignments and check packages**: the affected devices are on the left, those dropped by saving are listed separately on the right.
- **Pinned devices** in the sidebar can be moved by holding down the mouse button. Visiting one no longer changes their order.
- The role matrix is taller, and the texts about storage and retention are easier to understand.
- “Run all checks” in the “…” menu now shows “Run requested”.

## [0.76.0] - 2026-12-25

Agent version: 0.81.0, Bastion Connect: 1.17.1 (unchanged). On first start Bastion extends the database. Checks, silent uninstall and the changes on the Mac need agent 0.81.0. **After the update, the new permissions “View checks” and “Change and run checks” are only included in full access.**

### Added
- **Checks**: Bastion monitors your devices. A check measures directly on the device and keeps running there even while the device cannot reach Bastion. The results are then delivered later. The first sensor is **Ping** with response time, packet loss and your own thresholds for warning and critical. More will follow.
  - “Checks” tab on the device with status, message and source. A red or orange dot on the tab shows open alerts. Every check can be run individually, or all at once.
  - Detail view with history, key figures and all measurements. Clicking a message shows it in full, with “Copy”.
  - **Interval**: every minute up to every 12 hours, custom, once or several times a day at fixed times (in the device's time zone, optionally catching up at startup) or **“Live”**. The device then measures continuously and the view updates along with it.
  - “New check” shows under “Preview” which sensors are planned or in development. The list is still empty.
- **Check packages**: a tab next to the assignments. A package bundles checks and places them on the matching devices through assignments. With “If”, “Else if” and “Else”, devices in the same package get different checks.
  - Two switches per check: “Roll out” (is it on the devices?) and “Released” (does it run there?).
  - Tiles show before saving how many devices are affected and how many results are created per day.
  - On a device, a check from a package can be detached and configured separately, linked again later, or changed right in the package.
- **Alerts**: warning and critical open an alert, OK closes it. The new “Alerts” page shows them as a list, a table or by device, with filters and templates. Alerts can be acknowledged and snoozed, and individual checks set to “No alert”. Run, acknowledge and snooze sit right in the row and stay visible on the right when you scroll sideways. “Only recurring (30 days)” shows checks with at least three alerts in that time. A server going offline also opens an alert. The cockpit has matching tiles. Bastion does not send outside notifications such as email yet.
- **Network devices have their own checks**: the monitoring device only measures, the check and the alert belong to the network device. The “Ping” checkbox creates the matching check by itself. If the monitoring device fails, this is shown on the network device.
- **Sensors** are separate, signed packages with their own version. Bastion gets new ones from GitHub, without an update of Bastion or the agent. A device only loads the sensors it has a check for. Settings → “Sensors”: versions, test devices and release.
- **Sites** now have a full address (street, address line 2, postal code, city, country), phone, email and several contacts. An address already entered is kept. For customers and sites, the country is chosen from a searchable list.
- **Programs packaged with Inno Setup or NSIS** are now uninstalled silently by Bastion, even if they do not provide a silent command themselves.

### Changed
- **Filters have three states everywhere**: the first click on a value shows only this one (green), the second everything except it (red), the third clears it.
- Clicking an area in the sidebar resets its remembered filters. The arrow that collapses the sidebar sits on the dividing line and jumps to where the mouse is.
- **Availability**: time in maintenance mode and a restart of Bastion no longer count as device downtime.

### Fixed
- Mac: apps without Homebrew could not be replaced (“Operation not permitted”). The old app is now kept until the new one is in place. If macOS needs a permission, Bastion says which one.
- In the English interface, many fields in the assignment editor were in German.

## [0.75.1] - 2026-12-24

Agent version: 0.80.1, Bastion Connect: 1.17.1.

### Fixed
- **Manufacturer, model and serial number were empty after a PC was shut down or started.** At those moments Windows does not answer some queries, and Bastion took that for the new state. What was already known now stays, and the agent asks again later. This already helps with older agents, but only for these details and the drives.
- **The same problem in other places**, on Windows, Linux and macOS:
  - Domain, organizational unit, device type (a server could show up as a workstation) and laptop detection
  - Drives (SSD flag, partitions without a letter), memory, monitors, graphics, BIOS and mainboard
  - Software, for example programs of a user who is just signing in or out. They were then also listed as “removed” in the change history.
  - Services on Linux and macOS, users in Proxmox and who is an administrator in a domain
  - Antivirus and the areas in the “System” tab when only part of them answered
- What is really gone still disappears, for example uninstalled programs. If an area does not answer completely for the fourth time in a row, Bastion takes what is there.
- **Chat and remote control overlapped**: the chat notification and the “Remote control active” window used the same corner. They now stack, on Windows, Linux and macOS.

## [0.75.0] - 2026-12-24

Agent version: 0.80.0, Bastion Connect: 1.17.0 (both unchanged). **After the update, the new permission “Maintenance and backup” is only included in full access.** Bastion needs the Docker socket to install updates itself. `docker-compose.yml` contains the two places for it, commented out and with a note. Everything else works without it.

### Added
- **Back up and restore Bastion**: one file with the database, settings, keys and all uploaded files, encrypted with your password. You can restore it in the settings or, on a fresh server, right in the initial setup. Bastion checks the file first and shows what it contains and which devices were only added later. If something goes wrong, everything stays as it was. `docker-compose.yml`, `.env` and the `certs` folder are not included.
- **Settings → “Maintenance”**:
  - Create, download, restore and delete backups.
  - Search for updates: Bastion, agent, Bastion Connect, PostgreSQL, RustDesk, extensions, vulnerability and location data.
  - Install an update of Bastion. Bastion backs itself up first. If the new version does not start, the old one comes back on its own, including its database. An image you built yourself is only replaced after you confirm it.
  - Restart Bastion.
- **Chat during remote control**: the “Chat” button opens the conversation to the right of the screen, also in full screen, with a counter for new messages. With several users, the one whose session you see is selected.
- **Filter templates** can be overwritten with the current filter (with “Undo”), renamed and colored. The button shows the selected template and whether the filter differs from it. This applies to devices, users, inventory and the Activity Feed.

## [0.74.0] - 2026-12-24

Agent version: 0.80.0, Bastion Connect: 1.17.0 (unchanged). Bastion extends the database on first start. The agent log on the server, Defender exclusions, details per backup run and the space warnings of Veeam Agent need agent 0.80.0. **After the update, the new permissions “Change Defender exclusions” and “Change Veeam space warnings” are only included in full access.**

### Added
- **Agent log on the server**: agents continuously send their log to Bastion, warnings and errors within a minute at most. “Agent log” on the device can now be read, searched and downloaded even when the device is off. Settings → “Data & retention”: retention (default 30 days), size per device (default 10 MB compressed) and a switch to turn it off completely.
- **Add and remove Defender exclusions**: folders and files, file extensions and processes, on the device under “System” or for several devices in the inventory. Bastion warns about risky exclusions such as an entire drive. The agent does not bypass a policy or tamper protection, it reports the reason instead.
- **Details for every backup run**: a click on an entry in the backup history or on a box of the job shows start and end, processed, read and transferred data, speed, bottleneck, backed-up systems and messages, as far as the backup program provides them.
- **Space warnings of Veeam Agent** can be viewed and changed, on the device under “System” or for several devices in the inventory: the limit for “Backup target almost full” and the warning for backed-up drives. Veeam has no switch to turn off the one for the backup target, “Practically off” only warns below 1%.
- **Bastion Connect** explains in its window what it is for and that you only need it on a PC without the agent.

### Changed
- **Devices that were shut down**: a controlled shutdown no longer counts as an outage. The time has its own color in the availability view and is not part of the percentage. This applies to earlier periods as far as the Activity Feed still knows about the shutdown.
- When a device is off, the inventory shows “Waiting” instead of “Overdue”, and the restart status tells how long it had been running until the shutdown.
- On a customer, the sites are collapsed at first. The browser remembers which ones you expand.
- Demo: Bastion Connect, the installation and blocked downloads show an explanation instead of “Error 403”.
- Veeam Agent: only messages that state the end of a run count as a result.

### Fixed
- Defender exclusions set via Intune whose name ends in 0 were shown without the zero.
- Some texts stayed German in English: conditions and actions in the assignment editor, the backup and power cards on the device and a few column headers under “System”.

## [0.73.0] - 2026-12-24

Agent version: 0.79.1 (unchanged), Bastion Connect: 1.17.0. Bastion extends the database on first start. After the update everything stays German until you change the setting.

### Added
- **Bastion in English**: web interface, sign-in page, notices and CSV files.
  - Every user picks language and date format under “My account”. The default for everyone is under Settings → “Language”, optionally “As in the browser”.
  - The language can be switched on the sign-in page before signing in.
- **Language files**: one JSON file per language to download, edit and upload. This also lets you add more languages. Missing texts stay German and are listed.
- **Bastion Connect** now follows the language of the device everywhere, including setup and the VPN list. The agent window already did.

### Changed
- **Device list**: the area above the table takes up less space, so more devices are visible. The table itself is unchanged.

## [0.72.0] - 2026-12-24

Agent version: 0.79.1, Bastion Connect: 1.16.0. Without `DEMO_MODE` nothing changes in normal use.

### Added
- **Demo mode** for showing Bastion on a public server: `DEMO_MODE=true` in `.env`, setup in the [README](README.md#demo) (German).
  - Bastion creates seven made-up companies with 45 devices, including inventory, vulnerabilities, network devices, chat and the history of the last months.
  - Sign in with admin / Admin. Both fields and the second factor code are already filled in, the passkey option is visible.
  - The server acts out jobs for devices: services, updates, software, VMs, containers, users, chat, scans and speed test.
  - Remote control, shell, file browser, uploads and real agents are blocked. Users, passwords and branding are view-only, and the server does not call anything on the internet.
  - Everything is recreated every night at 4 a.m. and with “Demo zurücksetzen”.
  - Demo mode does not start on a database with real data, and a demo database does not start in normal use.

### Fixed
- Ordinary PCs reported “Agent beeinträchtigt” (agent degraded) because the agent queried domain controllers and unused accounts there. It now only does so on domain controllers.
- Time sync and Windows 11 readiness failed on Windows with an error about “de-de”.

## [0.71.0] - 2026-12-24

Agent version: 0.79.0, Bastion Connect: 1.16.0. Bastion extends the database on first start. The new inventory areas, changing shares, printers and power settings, backups and the new registry editor need agent 0.79.0. **After the update the new permissions are only part of full access**, give them to other roles under Settings → “Rollen & Rechte”.

### Added
- **35 new inventory areas**, on the device in the “System” tab and across all customers:
  - **Programs**: browser extensions, other remote support tools, Store apps, Office licence, default apps, containers.
  - **Device**: connected devices, RAM slots, mobile broadband, power, backup, time sync, Windows 11 readiness with the reason, and end of support for Windows and Linux.
  - **Security**: Defender exclusions, SSH keys, Mac protection, management profiles.
  - **Users**: user profiles with size and last use, network drives, OneDrive, Outlook files, Entra ID & Intune, group policies.
  - **Network**: Wi-Fi profiles (names only), VPN connections.
  - **Server**: SQL Server, IIS, DHCP, DNS, Exchange, domain controllers, unused accounts, licences, cron jobs and timers.
- **Search the whole inventory**: one term across all areas, showing where it was found, with CSV export.
- **Backup**: Veeam Backup & Replication, Veeam Agent and Windows backup with last run, result and history. Jobs can be started and show their progress.
- **Shares**: create, change and remove them, including the permissions on the folder. Bastion saves the previous permissions and restores them on request. On Linux with Samba, on the Mac with file sharing.
- **Printers**: rename, share, move to another IP address, pause and delete, print a test page and clear the queue.
- **Power**: change the power plan, times, buttons, lid action and fast startup, also for several devices at once.
- **Registry editor**: context menu, rename, export as .reg, view permissions, and search the whole registry with filters and CSV.
- **Delete services**: asks first and keeps a backup for restoring. System services and the Bastion agent are blocked.
- **Users and groups**: choose the groups while creating a user. Create, rename, fill and delete local groups.
- **Cron jobs**: create and edit them on Linux and the Mac.
- **Delete user profiles** (Windows), only while the user is not signed in.
- **Set default apps** (Windows): for web pages, mail links, PDF and other files. Bastion does not overwrite an existing policy from elsewhere.
- **File browser as the signed-in user** (Windows): with their permissions and network drives.
- **Fields & tags** (settings): all tags and where they are used; create, assign, rename, colour and delete them.
- **Agent icon**: new context menu on Windows with icons and counters, plus “Run inventory now” on all systems.
- **Internet provider** on the device below the public IP and as a column in the device list. Bastion looks it up on your own server.
- **Network devices**: set the limit for reading all SNMP values and the vendor OIDs on the device, raw data as JSON, matching MIB files on the device.
- **Chat**: the user gets a note when a conversation is marked as done. The text can be changed or switched off.

### Changed
- **Inventory**: clicking a row shows its details, the name takes you to the device. Choose under “Mein Konto” whether they open in the middle or on the right.
- **Tags** have three levels: only here, here and inherit, inherit only. The choice stays when you enter several tags.
- **RustDesk** can take over access from remote support, no longer the other way round. What applied before stays the same after the update.
- **Assignments**: conditions with identifiers such as the customer number show the matching name. Customers and devices can be found by name.
- **Last user** is shown as “device\user” or “domain\user” everywhere.
- **Hidden files**: an eye shows them in every file browser and folder picker (default: off).
- Buttons for removing and deleting are red everywhere. Excluding a whole drive from the vulnerability scan shows a warning.
- On narrow screens you pick the inventory area from a list.

### Fixed
- When a device could not read part of the inventory, it looked as if there was nothing. Now the devices without data are listed with the reason.
- After switching off “always visible” the agent icon stayed next to the clock. It now returns to its previous place.
- Backups from the same millisecond could be listed in the wrong order.

### Known limits
- Not yet tested on real devices: everything new on Windows and macOS, including Veeam, Exchange and the server roles. It has been tested on Linux.
- Veeam Backup & Replication: the agent runs as SYSTEM and needs the “Veeam Backup Administrator” role in Veeam. From version 13, PowerShell 7 is required on the server.
- With several Veeam Agent jobs on Windows, starting one needs the job ID. Bastion does not read the Veeam Agent for Linux and Mac.
- Default apps apply from the next sign-in in a domain or with Entra ID, otherwise only to users signing in for the first time.
- End of support for macOS stays “unknown” because Apple gives no date. The Windows 11 check does not cover graphics.

## [0.70.4] - 2026-12-24

Agent version: 0.78.0, Bastion Connect: 1.15.0. Bastion extends the database on first start. Queued actions, more inventory, sessions, Flatpak and Snap, tool updates and SNMP values need agent 0.78.0. For the world map the server needs outgoing HTTPS to `download.db-ip.com` and `download.geonames.org`.

### Added
- **Queued actions for offline devices**: Bastion remembers what you change on a switched-off device and does it the next time the device connects.
  - This covers users and groups, services, autostart, tasks, firewall rules, software, updates, name, time zone, restart and messages.
  - The device page shows what is waiting and who asked for it. Until it runs you can take it back.
  - Actions expire after 30 days, a restart after 24 hours (settings → "Allgemein").
- **More inventory**: new tab "System" with security (TPM, Secure Boot, activation), network, open ports, shares, printers, drivers, certificates, errors and warnings. Plus details about VMs and containers.
  - Everything is stored and visible while the device is offline. "Live abfragen" fetches the current state.
  - The inventory also runs after startup, on shutdown and after a lost connection.
  - The agent only sends what has changed. When everything is sent again is set under settings → "Überwachung": from hourly to every 30 days, at a fixed time if you like.
- **World map**: shows where your devices are. The location is set by hand, comes from the site's address or roughly from the public IP. Bastion looks it up on your own server, no IP goes to a third party. Streets from OpenStreetMap can be switched on (default: off).
- **Topology**: draws what agents, network devices and the network scan report, from the internet via routers and networks down to the device. With filters, full screen and movable boxes.
- **Who is signed in?** The columns "Benutzer" and "Sitzung" in the device list show whether someone is active, has locked the screen, is disconnected or signed out, and since when. The same is shown at the top of the device page and under "Benutzer / Gruppen".
- **Search**: finds several words in any order, even incomplete ones, for example "muster dc01". Also tags, custom fields, notes, assignments and device categories. It never searches password fields.
- **Flatpak and Snap**: search, install, update and remove, including Flatpaks of single users. On Linux, APT and RPM packages can be removed from the software list as well.
- **SNMP MIBs** (settings → "SNMP-MIBs"): upload the vendors' MIB files, one, several or as a ZIP. If a module is missing, Bastion names it.
  - On network devices "Alle Werte lesen" reads everything the device reports via SNMP. It is shown as a tree or a list, with names, search and CSV export.
- **Update the tools of the background mode**: automatically after 30 days or another interval (settings → "Fernwartung") and right away with "Tools aktualisieren". If that fails, the existing copy stays.
- **Vulnerability scan at a fixed time**: instead of a time window, with an option to catch up on a missed scan.
- **Sensors** (settings → "Sensoren"): page for the monitoring to come, the catalogue is still empty.

### Changed
- **Deleting several entries at once** now works in almost all lists.
- **Unsaved changes**: all forms remember what you started to enter and offer it again the next time. Passwords, tokens and keys are left out.
- On network devices "Bearbeiten", "Fernwartung einstellen" and "Entfernen" are now in the "…" menu.

### Fixed
- Remembered input in dialogs also contained the RustDesk key. The browser no longer remembers secret fields.
- Some messages showed large numbers in English notation.

### Known limitations
- These cannot be queued: shutdown, remote sessions, task manager, files, cleanup, switching the whole firewall on or off, searching for updates and controlling VMs and containers. Software can only be queued with its exact package ID.
- A public IP often only leads to the nearest larger city.
- The topology does not know switch ports. It assumes /24 for networks without a reported mask and draws them dashed.
- Macs only report crash reports instead of the system log.
- Not yet tested on real devices: everything new on Windows and macOS, and Snap with the real store. It has been tested on Linux.

## [0.70.3] - 2026-12-24

Agent version: 0.77.0, Bastion Connect: 1.14.0. Bastion extends the database on first start. Shortcuts, branding on the device, folder selection and locking servers after a session need agent 0.77.0. The rules for remote access and automatic sign-out change nothing after the update until you set them.

### Added
- **Branding** (settings → "Branding"): name, subtitle, colour and logo of your company.
  - Web interface: top left, in the browser tab, on the sign-in page and as an installed app. Bastion adapts the colour for the light and dark theme so that everything stays readable.
  - Agent: title, subtitle and your own icon next to the clock, one each for dark and light taskbars. A customer's logo and colour take precedence.
  - Sign-in page: your own background image and adjustable opacity of the sign-in window.
  - A preview shows everything before saving. Whatever stays empty keeps showing Bastion.
- **Rules for remote access** (settings → "Fernwartung"): allow or block 17 functions one by one, for example terminal, file browser, VPN and router control. Separately for workstations, servers and network devices, globally and per customer, site, device and assignment. The server enforces them, for administrators too.
  - The visual clean-up of the screen can also be blocked. On request Bastion locks servers after the session and tells the user how long it took.
- **Activity feed** with colours, severity, IP address and filters. A click on an entry shows all details: who, when, where, duration and what changed, before and after.
  - New tab "Zeiten": how long remote sessions, terminal, file browser, VPN and the other tools were open, with filters, totals and CSV export.
  - On the device the tab "Änderungen" is now called "Activity Feed" and shows actions and changes in one list.
- **Automatic sign-out** (settings → "Anmeldung"): when the browser is closed, when the PC is locked (Chrome and Edge) and after a time without input, including "Unbegrenzt". Under "Mein Konto" everyone can be stricter.
- **Shortcuts to the agent window** on the desktop and in the start menu (settings → "Agent-Oberfläche", default: off). The agent recreates deleted ones.
- **Add users to local groups**: choose from all local users of the device.
- **Pick folders live**: for the vulnerability scan "Durchsuchen" shows the folders of a device that is currently online.
- **Global exceptions**: select several and remove them together.

### Changed
- **Deleting always asks first**, also for conditions, list entries, cockpit tiles and tags on a device.
- **Drop-down fields** only open when you click the field itself and close when you click elsewhere.
- The time until automatic sign-out (default: 12 hours) now counts from the last real input. An open page that refreshes itself no longer keeps you signed in. An open remote session still does.

### Fixed
- After "Benutzerdefiniert" a fixed interval such as "Täglich" could no longer be selected.

### Known limitations
- Values before and after are only available for entries from this version on. For notes, scripts and credentials the feed only says that they changed.
- A new block does not end running sessions. Anyone who knows the RustDesk password can still reach the device, and a VPN into the network also reaches blocked network devices there.
- "Unbegrenzt" applies until the server restarts; after that everyone has to sign in again.
- Shortcuts, the custom icon, locking after the session and signing out when the PC is locked have not been checked on real devices yet. Linux does not reveal the colour of the panel, so the icon for dark panels is used there.

## [0.70.2] - 2026-12-24

Agent version: 0.76.0, Bastion Connect: 1.13.0. Bastion extends the database on first start. Much of this needs agent 0.76.0. Assignments, custom fields and settings keep working as before after the update. Bastion downloads the vulnerability data from NVD and Microsoft again once, which takes a while.

### Added
- **Assignments with if, then and else**:
  - An assignment can hold several rules, each with its own conditions and its own "Dann": agent updates, agent interface and remote access. "Sonst" applies to devices that no rule matches. AND and OR can be mixed; AND binds tighter and is framed.
  - Exceptions for devices, customers, sites, tags and other assignments, with a note. They take precedence over all rules. Under settings → "Zuweisungen" they apply to every assignment.
  - New conditions: device, customer, site and time window. Rules can be switched off or limited in time.
  - "Gerät prüfen" shows what applies to a device and why. A preview lists the changes before saving. Bastion warns about contradictions and marks rules that never apply.
  - Changes can be tested on single devices first and rolled out step by step. The history restores earlier versions. There are also templates, export and import.
  - Assignments have tags. The list shows how many devices are affected, and a click names them.
  - Devices, customers and sites show their assignments. You can also exempt them from there.
- **Custom fields**:
  - Switches define where a field appears: customer, site, servers, clients, Mac, Linux, network devices. Each level has its own value. With "Vererben" a value also applies below, and you choose who inherits it.
  - "Nur bei" limits a field to certain customers, sites, devices, tags or assignments.
  - New types, for example coloured choices, multiple choice, multi-line text and link. Also required fields, a history per value, sorting by dragging, CSV import and one value for several devices at once.
  - A script can fill a field on the device. It runs with the inventory, and "Testen" shows the result first.
- **Inherited tags**: a switch per tag on customers and sites. The device then shows the tag with "vererbt von …". Sites now have their own tags, and assignments can pass theirs on to all affected devices.
- **Users / groups on the device**: the tab now also shows all local groups with their members. The inventory lists them for all devices.
- **Links** to web pages on devices, network devices and customers.
- **Device name**: the name in Bastion can be changed and reset to "Automatisch". The computer name stays as it is.
- **Device categories** for network devices: create your own, with icon and colour (settings → "Netzwerk"). The ports for the network scan have their own tab there.
- **Time zone for schedules** per customer, site and device. "02:00" then means 2 a.m. at the customer.
- **Availability**: can be switched off for workstations, globally and per customer, site and device. The displayed period can be set.
- **Excluded services**: a list with wildcards (settings → "Überwachung"). It only takes effect once service monitoring arrives.
- **Several devices at once**: restart, send a message, take inventory, scan for vulnerabilities and set custom fields.
- **Context menus** for recently used devices and assignments. Recently used devices can be pinned.
- **Agent icon**: a right-click lists the sections and opens them directly. On Windows 11 (22H2 or later) and Server 2025, Bastion can keep the icon next to the clock (default: off).
- **RustDesk credentials** in the "…" menu: ID and password, hidden and ready to copy.
- **Speed test** can be cancelled.

### Changed
- **"Infrastruktur" is now called "Inventar"**. Old addresses still work.
- **Vulnerabilities**: if a vulnerability depends on another program or on hardware, Bastion checks for it. If it is missing, the vulnerability does not count. If that is unclear, it is marked "Bedingt" with the reason and counted separately. Devices without vulnerabilities are left out of the device list.
- **BitLocker** is in the menu of all Windows devices, including Windows Home. If it does not work, Bastion gives the reason.
- **Closing windows** with a click next to them. Unfinished input is kept as a draft, passwords are not.
- **Roles & features** as a tree: parents on top, children indented.
- **Drag and drop** shows everywhere what you are moving and where it will go.
- **Availability timeline**: larger buttons, highlighted on hover. At the zoom limit the mouse wheel no longer scrolls the page.
- **Agent window** always opens with "Ihr Gerät".
- **Chat**: conversations can also be marked as done in the small chat window.
- **Serial number** exactly as the BIOS reports it, also for self-built PCs.
- **Speed test window** is wider, the history fits without scrolling.

### Fixed
- The badge "Antwort im Chat" in "Nachrichten an Benutzer" was too large.
- Coloured badges such as "Hauptsitz" had no border.

### Known limits
- Bastion does not evaluate requirements of vulnerabilities in Microsoft 365 Apps.
- "Always next to the clock" and BitLocker on Windows Home have not been checked on real devices yet.

## [0.70.1] - 2026-12-24

Agent version: 0.75.0, Bastion Connect: 1.12.0. Bastion extends the database on first start. Much of this needs agent 0.75.0. Rules for local groups are switched off after the update.

### Added
- **Chat**: both sides see when the other one is typing and can send pictures and files, also by pasting and dragging. The size limit and whether users may send files can be set.
  - Chat has its own entry in the side bar. The icon at the top opens and closes a small chat window, and the page behind it stays where it was.
- **Message to users** in the look of Bastion Connect, with a choice of recipients on terminal servers. You see who has seen it and confirmed it with OK. A reply reaches you as a chat.
- **Admin passwords**:
  - The name of Bastion's own account can be chosen. An existing account is renamed, except on the Mac.
  - "Sofort" changes the password as soon as the window showing it is closed.
  - Whoever views a password gives a reason, which is recorded in the activity feed (can be switched off).
  - The account can be hidden on the Windows sign-in screen and enabled only when needed. If the device cannot reach the server for a while, the agent enables the account by itself (default: after 15 minutes).
- **Local groups** ("Infrastruktur" and device → "Benutzer"): define who may be an administrator or user on Windows devices. Bastion reports deviations or corrects them. Before saving you see what changes on which device. Bastion never removes the last usable administrator. The new permission "Lokale Gruppen festlegen" is only part of full access after the update.
- **Vulnerabilities**:
  - The scan shows its progress in percent.
  - How often and in which time window Bastion scans can be set, from hourly upwards, for all or per customer, site, assignment and device.
  - Folders can be ignored, also with wildcards such as `C:\Users\*\Downloads`. Findings from there are listed with the reason under "Ausgeblendet".
  - Devices have a search and filters for severity, update and type.
- **Updates, "Weitere Quellen"**: checkboxes and "Alle installieren" on all systems, and the output appears at once. Bastion can close a running program, update it and start it again.
- **Device list**: new column "Updates" with a filter, for example "at least 1".
- **Columns in all tables**: the icon at the right of the table header opens "Spalten anpassen". There you show and hide columns and change their order, by dragging or with the arrows. Drag the edge of a column to change its width, a double-click fits it to the content. Bastion remembers everything per user. Small tables in dialogs are excluded.
- **Installation tokens**: "Token anlegen" now only creates a token, with customer, site, system (also "Alle"), validity, maximum number of uses and a note. The list shows when and by whom a token was created.
- **Availability**: the timelines can be zoomed with the mouse wheel and moved by dragging. A click on an outage shows it in the timeline.
- **Hardware overview**: operating system, feature update and build in separate columns. Processor and graphics card are shortened, the full name appears on hover. The serial number can be copied, and the device column stays in place when scrolling sideways.
- **"Benutzerdefiniert"** (custom value) for maintenance duration, retention, admin passwords, inventory, restart, messages and CVE updates.

### Changed
- **Installing the agent**: the scripts check rights, system, server and token first and name the reason if something is wrong. If an error occurs, the old agent keeps running. A second run changes nothing, so installation by group policy works too.
- **Smoother background mode**: until now the agent fetched all windows one after another, at most twelve times a second. Now every window is drawn on its own, and the front one has priority. The current frame rate is shown at the bottom.
- **Chat messages arrive at once**, before it could take a few seconds. Clicking the notice opens the normal agent window with all sections.
- **Automatic reply in the chat** is also sent in an open conversation if no technician has written for a while (default: 30 minutes).
- **Expanding rows**: in lists a click anywhere on the row is enough.
- **Cockpit**: the bar "Updates ausstehend" is gone, "Software-Updates ausstehend" stays. The logo at the top left opens the cockpit.

### Fixed
- Scrolling in the chat window also scrolled the page behind it.
- After signing in, "back" led to the sign-in page again.
- Vulnerabilities: the updaters of Edge and Chrome counted as outdated browsers, WebView2 was listed twice, and the same CVE was counted several times.
- A filter on a hidden column could not be seen. The line above the table now names it.
- "Select all" for updates did not always mark every visible entry.
- The virtual graphics card of QEMU was only shown as a number.
- Improved one spot reported by the code check (CodeQL).

### Known limits
- Bastion manages local groups on Windows only, and not on domain controllers.
- If Bastion Connect is missing on a device, the operating system shows the message. Bastion then cannot see whether somebody confirmed it.

## [0.70.0] - 2026-12-23

Agent version: 0.74.0, Bastion Connect: 1.11.0. Bastion extends the database on first start. Background mode, admin passwords and chat need agent 0.74.0. Admin passwords and chat are switched off after the update.

### Added
- **Background mode for Windows** (device → "Werkzeuge"): a separate, hidden desktop where you work without disturbing the user. Everything runs as SYSTEM.
  - A bar at the bottom lists the open windows. Programs and your own files can be started directly.
  - It comes with 298 tools from Sysinternals and NirSoft. The device downloads them straight from the vendor, and the agent checks the signature or checksum before every start. Programs that read passwords or credentials are not included.
  - If the device delivers no picture, you see the reason, with "Neu starten", "Normale Fernwartung" and "Agent-Log".
  - If the connection drops, the windows stay open for 10 minutes. Every start is recorded in the activity feed.
- **Admin passwords**: Bastion sets a separate long password for a local admin account on every device and changes it regularly, optionally also after somebody has viewed it.
  - Can be set globally and per customer, site, assignment and device. Overview and archive are under "Infrastruktur".
  - Domain controllers and devices with Windows LAPS are left out.
  - **Important:** the key is a file, `keys/admin-passwords.key`, in the data folder of the server (volume `server-data`), not in the database. Without this file the passwords can no longer be read. Back it up separately from the database.
- **Chat with users**: you write from the device or on the "Chat" page, the user gets a notice next to the clock and replies in the agent window. This also works while the agent window is switched off.
  - Every user only sees their own conversation. The lock screen only says that there is a message.
  - Settings include whether users may write first, the name of your company, an automatic reply and how long messages are kept.
- **Search (Ctrl+K)** now also finds contacts with phone and e-mail, single settings with their current state, permissions, and CVE numbers with the affected devices.
- **Cancel a vulnerability scan**: for one device or for all. The number of scans running at the same time can be set (default: 10).
- **Permissions**: the new permissions for background mode, admin passwords and chat are only part of full access after the update.

### Changed
- **The vulnerability scan searches all fixed drives**, including the Windows folder. It therefore takes longer than before.
- **Vulnerability view**: the side panel is wider and can be resized. It shows the missing update (KB), the vendor's page, related CVEs and more detailed evidence. Customers get the severities as a ring, and devices can be expanded.
- **Agent log**: shows result and duration of every job, jumps to a date and pages through the whole period. "Ausführliches Log" records everything for 24 hours. Passwords, scripts and chat messages never appear in it.
- **Less memory**: the agent needs far less when idle, and after inventory, scans and remote sessions it releases what it no longer needs. Measured on Linux: 34 instead of 138 MB, and 44 instead of 268 MB after a scan. In return it takes up about 50 MB more disk space, while the download stays the same size.

### Fixed
- **The vulnerability scan got stuck at "Scan startet gleich …"** if a program had invisible characters in its name. After that no scan started on other devices either. Bastion now removes such characters everywhere, when reading them on the device and before saving.

### Known limits
- Background mode: modern apps such as Windows Settings may stay black there. Antivirus software flags some of the NirSoft tools.
- On a Mac, Bastion's admin account cannot unlock a FileVault disk at startup.

## [0.69.0] - 2026-12-23

Agent version: 0.73.0, Bastion Connect: 1.10.0 (unchanged). Bastion extends the database on first start. After that the server downloads around 1 GB of CVE data once, which takes a few minutes. The database grows by about 700 MB, and the server needs around 1 GB of memory during that time.

### Added
- **Vulnerabilities** ("Sicherheit" in the menu, plus a tab on every device and customer): shows known security flaws in Windows, macOS, Linux packages and applications, with severity, fixed version and whether the flaw is already being exploited. Clicking a CVE opens its page at the NVD.
  - The server downloads the public lists from CVE.org, NVD, CISA, Microsoft, Debian, Ubuntu, Red Hat, AlmaLinux, Rocky Linux and openSUSE and does the comparison itself. No information about your devices leaves the server.
- **Second check on the device**: for every match the agent looks whether the program is really there and in which version. The evidence shows both checks and where the program was found, for example the registry key or the file path.
- **Portable programs and old setup files**: the scan also finds programs that merely lie on the device as a file, for example in "Downloads". Can be switched off in the settings.
- **Scanning**: automatically once a day, and by hand for a device, a site, a customer or an assignment. Offline devices follow as soon as they connect.
- **Fixing**: "Größte Hebel" shows which update closes the most flaws. "Überall beheben" starts it on all affected devices after a confirmation that lists them. The button only appears if Bastion knows a matching update.
- **Ignore and false positive**: for a device, a site, a customer or everywhere, with a reason, and reversible at any time.
- **History** on the device: which flaws it once had, when they were found, and when and how they were fixed.
- **Data and retention** (Einstellungen → "Daten & Aufbewahrung"): how long Bastion keeps its logs, per area. The previous periods are the defaults. Bastion asks before shortening a period deletes anything. BitLocker keys are never deleted automatically.
  - It also shows the size of the database and of the server and database volumes.
  - CVE data can be refreshed by hand, and the interval can be set from hourly to manual only (default: every 6 hours).
- **Permissions**: viewing and managing vulnerabilities is only part of full access after the update.

### Known limits
- The subscription edition of Office (Microsoft 365) cannot be matched, LTSC 2021 and 2024 can.
- Flaws without a fix from the Linux distribution only count with the switch "Auch ohne Korrektur der Distribution".
- Programs recognised by name only are marked as such in the evidence.

## [0.68.8] - 2026-12-23

Agent version: 0.72.0, Bastion Connect: 1.10.0 (unchanged). Bastion extends the database on first start. All users have to sign in again afterwards.

### Added
- **"Werkzeuge" (tools) menu** on the device page (formerly "Shell starten"): now also holds autostart and tasks, the network scan and the speed test. The "Autostart" tab is gone.
- **Autostart and tasks**: entries can be deleted, scheduled tasks can be created and edited. This has its own permission, which is only part of full access after the update.
- **Filters in every table**: the funnel in the column header lists all values with their count, and you can tick several. The selection is kept in the address and survives a reload.
- **BitLocker archive** (Infrastruktur → "BitLocker"): keys of removed devices are kept until you delete them by hand. If a key changes, the old one stays under "Frühere Schlüssel".
- **Sign in with a passkey**: directly on the sign-in page, without user name and password.
- **Restart pending**: choose which reasons count under Einstellungen → "Überwachung". The hint is now coloured in tables.
- **Inventory**: interval adjustable from 15 minutes to once a day.
- **Restart agent** (menu "…"): restarts only the agent service, not the device.
- **Uninstall scripts** for Windows, Linux and Mac: under "Agent installieren" → "Deinstallieren" and attached to the agent releases on GitHub.

### Changed
- **Speed test**: now uses the public M-Lab servers by default, so it measures the device's internet connection instead of the line your Bastion server is on. Choose between several connections and a single one. It needs agent 0.72.0.
  - M-Lab publishes every measurement with the public IP address of the device. The dialog says so before the start.
- **Agent log**: kept for 30 days (50 MB at most) and across restarts. It is more detailed and can be searched and filtered by level.
- **Uninstalling** removes the agent completely in every way, including the old credentials. A reinstalled device is therefore no longer recognised automatically, but Bastion still suggests taking over the old entry.
- **RustDesk**: the button stays active for devices that are offline.
- **BitLocker** only appears in the "…" menu where it is possible.
- **Sign-in**: after a restart or update of the server all users have to sign in again.

### Fixed
- **Agent update got stuck**: if the connection broke during the download, for example during sleep, the agent accepted no further update until it was restarted. It now gives up after 60 seconds without data and tries again. The server restarts older agents that are stuck by itself, otherwise a hint appears under "Agent-Status".

## [0.68.7] - 2026-12-23

Agent version: 0.71.0, Bastion Connect: 1.10.0 (unchanged). Bastion creates two new tables on first start.

### Added
- **Autostart and scheduled tasks** (new tab "Autostart"): shows what starts with the system, at sign-in or on a schedule, with command, user, next and last run and result.
  - Entries can be switched on and off, tasks can be started by hand. Bastion asks before switching off entries that belong to the operating system.
  - Windows: registry, startup folders and Task Scheduler. Linux: systemd timers, cron and desktop autostart. Mac: LaunchAgents and LaunchDaemons.
- **Change history** (new tab "Änderungen"): keeps for one year what changed in software, hardware, users, IP addresses and operating system, with the value before and after. It fills up from this update on.
- **Speed test** (device menu "…"): measures download, upload and response time, either to your own Bastion server or to the internet via M-Lab. It only starts on click, states the data usage beforehand and shows earlier results.
  - M-Lab publishes every measurement with the public IP address of the device. The dialog says so, and your own server is preselected.
- **Permissions**: viewing autostart and tasks, changing them, and the speed test are only part of full access after the update.

### Changed
- **Extensions** stay switched on after the extension is updated. You only confirm when switching one on for the first time. If the notices changed, Bastion shows them but switches nothing off.
- **Device page**: if the tabs do not fit side by side, they wrap into several rows instead of disappearing at the edge.

## [0.68.6] - 2026-12-23

Agent version: 0.70.0, Bastion Connect: 1.10.0. Bastion creates two new tables on first start.

### Added
- **Chocolatey with your own package source** (Settings → "Paketquellen"): enter your own NuGet feed (for example Nexus or ProGet) or a network folder, and Bastion installs and updates programs from it. Without a source, Chocolatey stays off.
  - Several sources with an order, user name and password, for all devices or only for those matched by an assignment. "Testen" checks the source from a device.
  - Bastion only uses the sources in this list and leaves manually added ones alone. The public Chocolatey repository cannot be entered because of its terms of use.
  - Chocolatey itself comes from your own source, on all devices at once if you like, and keeps itself up to date from there.
  - The password is stored encrypted and appears neither in the log nor in the activity feed.
- **Take over programs** (Automation → "Übernahme"): a list of all programs on all devices for which your source has a package.
  - Take over single devices or all customers at once, always after a confirmation. Offline devices catch up later, waiting ones can be cancelled.
  - If a package only might match, you confirm it once. Bastion remembers that for all devices.
  - Programs that Winget already keeps up to date are hidden and can be shown.
- **Extensions from several GitHub repositories**: each has its own token and shows when Bastion last checked and what went wrong. The existing address is kept.
- **Agent window, order of the sections**: under "Agent-Oberfläche" you drag the sections into the order you want, globally and in every rule of its own.
- **File search in the agent window**: click a column to sort by name, folder, size or date modified, the window remembers your choice. Path, name and folder can be copied.

### Fixed
- **Input fields in the agent window**: selecting, copying, cutting, pasting and undo now work, with keyboard, mouse and right-click. On the Mac with the Command key.

## [0.68.5] - 2026-12-23

Agent version: 0.69.0, Bastion Connect: 1.9.0 (unchanged)

### Added
- **Extensions** (Settings → "Erweiterungen"): a signed file adds another package source for Windows to Bastion. Server and agent both check the signature and refuse foreign or modified files. Extensions survive an update of Bastion and can be switched off or removed at any time.
- **Extensions from GitHub**: given the address of a repository, Bastion looks there for new versions, also in a private one with a read token. Nothing is installed without a click. The token is stored encrypted and never shown again.

### Removed
- **Chocolatey** is no longer part of Bastion because of its terms of use. Programs that are already installed stay on the devices.

## [0.68.4] - 2026-12-23

Agent version: 0.68.0, Bastion Connect: 1.9.0 (unchanged)

### Added
- **Proxmox and Docker**: clicking a row opens the details.
  - Proxmox (VMs and LXC): system, processor, memory, network with IP addresses and VLAN, disks with used space, plus a "Snapshots" tab. Operating system, host name and IP addresses of a VM come from the QEMU guest agent.
  - Docker: image, uptime, restart policy, usage and limits, networks, ports and volumes. Only the names of environment variables are shown, the values never leave the device.
- **Registry editor per user**: under `HKEY_CURRENT_USER` you choose whose entries you view and change. The signed-in user is preselected. Users who are not signed in can be opened too, the agent loads their entries only for the single access. Under `HKEY_USERS` the name is shown next to the SID, and the audit log records the user.

### Fixed
- **Hyper-V**: in the dialog of a VM, the tabs "Übersicht" and "Prüfpunkte" were squashed on smaller screens and long values under "System" were cut off. "Prüfpunkte" now also shows the count.
- **Registry editor**: `HKEY_CURRENT_USER` showed the entries of SYSTEM without saying so. With older agents this is now stated.

## [0.68.3] - 2026-12-23

Agent version: 0.67.1, Bastion Connect: 1.9.0 (unchanged)

### Added
- **Failed updates**: the "Updates" tab has a new "Fehlgeschlagen" view after the history, with source, time and reason. If the update is still pending, you can retry it there. Once it succeeds, the entry disappears.

### Changed
- **RustDesk**: "Installieren", "Konfigurieren" and "Deinstallieren" are always listed in this order in the device menu and no longer depend on each other. Access can be set before installing.
- "Aus" in the configuration of a device now only blocks connections through Bastion, RustDesk stays installed. Switched off globally or for a customer, it is still removed as before.

### Fixed
- **Office** could not be updated when nothing else was pending on the device. It only reported that no updates were available. The device needs the new agent for this.
- **Mac**: the "Updates" tab was missing. It is now always there, even before the first scan and without Homebrew. If one source fails, the others still show up.
- **Mac**: apps without Homebrew were listed as "Nicht vergleichbar" in the "Software" tab although Bastion knows their latest version. They now show "Aktuell" or the new version. This includes Microsoft Edge.

## [0.68.2] - 2026-12-23

Agent version: 0.67.0, Bastion Connect: 1.9.0

### Added
- **Install Bastion Connect by script**: like for the agent, the dialog shows a command for Windows, Linux and Mac. At the top it shows the current version next to the one installed on your PC.
- **Microsoft 365 and Office**: the agent reports version and update channel, the server knows the latest version of each channel. Outdated Office appears in the "Updates" tab, counts under "Software-Updates" (software updates) and can be updated in the background without closing open programs. It only counts as updated if the version afterwards really is newer.
- **End of support**: a notice on the device and a column in the device list show how long Windows, Windows Server, Debian, Ubuntu and Proxmox VE still receive updates and whether there is a new major version.
- **"Weitere Quellen" (more sources) view** in the "Updates" tab. None of it runs with "Alle installieren" (install all), every row has its own button.
  - **Windows**: switch on updates for other Microsoft products, trigger apps from the Microsoft Store, search for and install BIOS and drivers from Dell, HP and Lenovo. A BIOS update only works on mains power, and Bastion suspends BitLocker until the next restart for it. Bastion never restarts on its own.
  - **Mac**: updates of macOS itself (display only if they need a restart), apps without Homebrew that have a newer version including handing them over to Homebrew, apps with their own updater.
  - **Linux**: newer images for running Docker containers, services that still run with old files after an update, and firmware through fwupd. Services have a restart button, the rest is display only.
- **Snap, Flatpak and Microsoft AutoUpdate** (Word, Excel, Teams and others on the Mac) are listed with the other software updates and can be installed there.

### Changed
- **Long lists** end at the bottom edge of the window on all pages. Only the list scrolls, no longer the page as well. If the window is too low for that, only the page scrolls.
- In the "Updates" tab you switch between "Verfügbar" (available), "Weitere Quellen" (more sources) and "Verlauf" (history) instead of scrolling past the first list.
- "RustDesk deinstallieren" (uninstall RustDesk) is red in the menu like "Gerät entfernen" (remove device).

## [0.68.1] - 2026-12-23

Agent version: 0.66.0 (unchanged), Bastion Connect: 1.8.0 (unchanged)

### Fixed
- **Firewall**: with many rules the page could be scrolled far beyond its end next to the list, so the sidebar and the list stopped in the middle of the screen.

## [0.68.0] - 2026-12-23

Agent version: 0.66.0, Bastion Connect: 1.8.0

### Added
- **Drives in the file browser**: it now starts with an overview of all drives as cards, with usage, free space and file system. "Laufwerke" (drives) at the top left always leads back there.
- **Storage analysis** ("Speicheranalyse") in every folder and on every drive card. The agent counts once, after that you move into subfolders without waiting. While it counts you see the progress and can cancel. The former limit of 2 minutes is gone.
- **File search** across all drives or only in the current folder, with filters for size, date and file type, for example all videos over 1 GB. Results appear as they are found. On Windows drives with NTFS the agent reads the file table directly, which is much faster.
- **From analysis and search** you can delete, download and open the folder.
- **Clean up** ("Aufräumen"): shows how much space temporary files, the recycle bin and update leftovers take, and deletes what you select after a confirmation. Temporary files only once they are older than 7 days. This needs the permission "Dateien bearbeiten" (edit files).
- **"Firewall" tab** on the device: on Windows you see and switch the firewall for domain, private and public, and can view, create, change, switch and delete inbound and outbound rules. On Linux this works with ufw and firewalld, on the Mac with the system firewall, each as far as the system allows. Without a known firewall there is no tab.
- **Firewall offline and live**: every inventory stores the state, so it stays visible when the device is offline. "Live abfragen" (query live) fetches it right away.
- **Protection against locking yourself out**: after every change to the firewall the agent checks that it still reaches the server and otherwise reverts the change. Whatever a group policy or device management dictates is marked and locked.
- **Permissions "Firewall ansehen" (view) and "Firewall ändern" (change)**: after the update only full access has them. Every change is in the activity feed.
- **File search in the agent window**: users find files by name and open the folder. The search runs with their own permissions, files from other users' folders do not appear. The section is off in existing rules and can be switched on under Settings → "Agent-Oberfläche" (agent interface).
- **Automatic test with old agents**: before every new image GitHub checks that published agents from 0.57.0 on can sign in to the new server and update themselves.

### Changed
- The count of software updates no longer includes programs that winget lists but cannot update. They are in the dialog "Software installieren" (install software) under "Nicht über Winget" (not through winget) with the reason. Once a newer version appears, the update counts again.
- File sizes in the file browser use a decimal comma, and TB from 1,024 GB.

### Fixed
- **Winget updates** that ended with "No applicable upgrade found" or "No installed package found": Bastion only looked for machine-wide installations. Now it tries again without that restriction and then in the account of the signed-in user.
- Winget errors show an explanation in German instead of the error number.
- Bastion reported an update as successful that winget had not installed at all.
- The server image now also contains security updates from Ubuntu that are still missing in the base image, currently for Perl.

## [0.67.0] - 2026-12-23

Agent version: 0.65.0, Bastion Connect: 1.7.0

### Added
- **Tab, window or overlay**: under "Mein Konto" (my account) you choose separately where remote control, shells, files, event viewer, registry editor, network scan and "URL im Agentennetz" (URL in the agent's network) open. Without a choice they keep opening in their own window.
- **Overlay**: a window floating on the page. You can move, resize and maximise it or move it to its own tab, and several can be open at once. It stays open and connected while you click through Bastion. The browser remembers size and position. Bastion asks before the browser tab is closed.
- **"In eigenem Tab öffnen"** (open in its own tab) is now also in the bar of shell, files, event viewer, registry editor and network scan. The folder, log or key you had open stays selected, for the shell a new one starts.
- **Delete and duplicate an assignment**: both now also work on the page of the assignment. The copy opens right away and starts inactive. Before deleting, Bastion shows which rules and settings use the assignment. As long as there are any, it cannot be deleted.
- **Referencing rules**: on the page of an assignment, "Wird verwendet in" (used in) lists every rule that uses it through "Mitglied von Regel" (member of rule) or "Name der Zuweisung" (name of the assignment), each as a link. Below it, "Verwendet selbst" (uses itself) lists the rules this assignment asks for in its own filter.
- **Recognise a device after reinstalling**: if the agent is uninstalled on the device and installed again later, the device gets its previous entry back, with notes, tags, custom fields and history. This applies to uninstalls from agent 0.65.0 on, as long as the device is still in Bastion. If the token belongs to another site of the same customer, the device moves there.
- **"Gab es dieses Gerät schon?"** (did this device exist before?): after reinstalling the operating system, or if an older agent was removed, the device page suggests matching old entries of the same customer, found by serial number, MAC address or name. "Übernehmen" (take over) continues the old entry, "Anderes Gerät" (different device) keeps both apart. This needs the permissions to edit and to remove devices.
- **Confirmation before uninstalling**: removing the agent from the Windows app list now asks first, in a window that looks like Bastion Connect. "Gerät entfernen" (remove device) in Bastion and the scripts still run without a question. If Bastion Connect 1.7.0 is missing on the device, Windows asks with a plain dialog.

### Changed
- Uninstalling on the device leaves one file with the old credentials behind, readable only by administrators and the system. Only a device that has it gets its entry back automatically, an installation token alone is not enough. A device that is still connected is never taken over. "Gerät entfernen" (remove device) in Bastion leaves nothing behind.

### Fixed
- **"URL im Agentennetz"** (URL in the agent's network) now shows the content area of the FRITZ!Box with its styling. The box loads its styles from an address without a protocol, and with Bastion behind HTTPS this request went to the wrong target.
- An assignment could be deleted although another one used it through "Name der Zuweisung" (name of the assignment). With negated conditions the other one then matched more devices.
- "Verwendung" (usage) in the list of assignments did not count references from other rules.
- "Wird verwendet in" (used in) and "Betroffene Geräte" (affected devices) show the new state right after saving.
- Under "Geräte am Router" (devices at the router) the router itself no longer has a "Sperren" (block) button, and the server refuses to block it.
- The "Bastion RMM Agent" had no icon in the Windows app list. Installed agents get it with the update.

## [0.66.0] - 2026-12-23

Agent version: 0.64.0, Bastion Connect: 1.6.1

### Added
- **Network devices without an agent**: add switches, NAS, printers, firewalls and other devices with "Netzwerkgerät hinzufügen" (add network device) in the device list. A device with an agent at the same customer monitors them via ping, SNMP or TR-064 and needs agent 0.62.0 for it.
- **SNMP** versions v1, v2c and v3 with system information, interfaces and a history of the network traffic for up to 30 days. New devices with v3 use SHA-256 and AES-128, older methods can be chosen and come with a warning.
- **TR-064 for FRITZ!Box and similar routers**: model, version, internet connection, public IP and the devices in the network. If the interface is not at the usual port, Bastion asks the router for it.
- **Control routers via TR-064** on the page of the network device: restart, reconnect the internet, switch the Wi-Fi and change port forwardings. With a FRITZ!Box also the guest Wi-Fi, waking devices in the network, blocking and allowing their internet access, searching for and installing updates, switching FRITZ!DECT sockets and saving the settings as a file. Bastion only offers what the router itself reports as a function.
- **Port forwardings with target and range**: choose the target from the devices at the router or enter its IP address. Ranges like 5000-5010 work too, up to 64 ports at once. TR-064 only knows single ports, so the router gets one entry for each. Bastion shows the range as one row and removes it as a whole. Ranges need agent 0.64.0.
- **Port forwardings with a FRITZ!Box**: according to AVM it only accepts them from the device they are for. If the target runs an agent, Bastion therefore adds them through that agent. It receives the router's credentials for this and does not store them.
- **Confirmation at the FRITZ!Box**: if it asks for a key press or a phone call, Bastion shows what to do on site and then continues by itself.
- **Permission "Router steuern"** (control routers): after the update only full access includes it. Every action is listed in the activity feed. The monitoring device needs agent 0.63.0 for it.
- **"Verbindung testen"** (test connection) in the dialog shows before saving whether ping, SNMP and TR-064 work, and what is wrong if they do not.
- **Open the web interface** via the VPN or as "URL im Agentennetz" (URL in the agent's network), also from the context menu.
- **"Übernehmen"** (adopt) in the network scan adds a found device with the dialog already filled in. The column "In Bastion" shows what is already there: "Mit Agent" (with agent), "Netzwerkgerät" (network device) or "Nein" (no).
- **Class "Netzwerkgerät"** (network device) in the device list and in assignments, plus the network device category as a condition. There are 25 categories to choose from, among them router, modem, phone system, video recorder (NVR), virtualization host and smart home. Tags, custom fields and notes work here too. Customer and site pages count these devices.
- **Remote control in a tab**: "In eigenem Tab öffnen" (open in its own tab) in the bar moves the remote control from its window to a browser tab.
- **"URL im Agentennetz" (URL in the agent's network) in a tab**: "In eigenem Tab öffnen" (open in its own tab) closes the window while the tunnel stays open. Open tunnels are listed the next time you use it on the device and can be ended there. Without use they close after 15 minutes.
- **Hint about a new Bastion Connect**: if an older version is installed on your PC, the top bar says so, with both versions and the download. Bastion knows the installed version once you have connected from there. PCs with an agent update themselves and show nothing.
- **"Agent deinstalliert"** (agent uninstalled): if somebody removes the agent at the device itself, via the control panel or with the script, the device shows this with the time instead of "Offline". Servers then raise no warning and no fault.

### Fixed
- Removing a device in Bastion aborted the uninstallation at the device if the agent there had never been updated.
- The description of the switch "Namen beim Kunden nachschlagen (DNS)" (look up names at the customer) in the "VPN" menu stayed when the mouse moved up and covered the entries above. Hints now disappear everywhere as soon as the mouse leaves the element, also after a click or a closed dialog.
- **"URL im Agentennetz öffnen"** (open URL in the agent's network) often showed only a blank page for interfaces with many files, for example a Synology NAS. When the browser requests very many files at once, they now wait instead of failing. No new agent is needed for this.
- **"URL im Agentennetz öffnen"** stayed at the loading symbol with some devices, for example DrayTek modems, because Bastion also treated plain data like a web page and changed it. The interfaces can now also read new cookies and custom headers of the device and start background scripts (workers).
- **"URL im Agentennetz öffnen"** shows pages that are loaded later with their styling. Interfaces like that of the FRITZ!Box check which stylesheets are already loaded and saw other addresses than expected.

## [0.65.0] - 2026-12-23

Agent version: 0.61.3, Bastion Connect: 1.6.1

### Added
- **Remote control for Linux** with picture, mouse, keyboard and clipboard, for devices with a graphical desktop. It works with X11 and Wayland, also with several monitors.
- **Remote control for the Mac**, the "Fernwartung" button is back there. Once, somebody at the Mac has to give "Bastion Fernwartung" two permissions, one for the picture and one for mouse and keyboard. If one is missing, the remote control window shows what to do, matching the macOS version. An option in the toolbar makes Ctrl act as ⌘.
- **Asking the user**: under settings, "Fernwartung" (remote control) you choose "Mit Abfrage" (ask) or "Unbeaufsichtigt" (unattended), separately for workstations and servers. The user accepts or declines the connection at the device. Without an answer it is declined after 30 seconds, waiting time and behaviour can be changed. If nobody is signed in, Bastion connects without asking, which can be switched off too.
- **Rules on every level**: globally, per customer, per site, per device and via assignments. They are independent of RustDesk, with "Zugriff wie bei RustDesk" its setting applies here as well. Every answer is listed in the activity feed.
- **Notice for the user**: at the bottom right, on the Mac at the top right, the user sees who has been connected since when and for how long, with a button to end the connection. Users can collapse it, only Bastion can switch it off.
- **Agent window on Linux too** with an icon in the system tray. If the desktop shows no icons, "Bastion Agent" in the start menu opens the window. The same settings apply as for Windows and Mac.
- **"Fernwartung" section in the agent window** on Mac and Linux too.
- **Sending key combinations to the device** can be switched on permanently in the profile.
- **Network scan** ("Netzwerkscan") in the "VPN" menu of a device: the device searches its network for printers, NAS, routers and PCs and shows name, IP, MAC, vendor and open ports. From there you can open the web interface or connect by SSH, RDP or VPN. Devices that are new since the last scan are marked. It only runs when somebody starts it. The ports to check are listed under settings, "Allgemein" (general).
- **Own IP ranges in the network scan**, for example for a second network behind a router: 192.0.2.0/24, 192.0.2.10-50 or single addresses, several separated by commas, 2048 addresses at most in total. Bastion remembers them per device. If the field stays empty, the network of the device is searched as before.
- **Additional ports in the network scan** can be entered right in the scan window. They are added to the ports from the settings, Bastion remembers them per device.
- **Names in the VPN**: with "VPN ins Agent-Netzwerk" your PC asks the DNS server configured on the device and so finds the names of the customer's network. Devices with an agent also get names such as `pc-01.muster-gmbh.bastion.internal`. The switch "Namen beim Kunden nachschlagen (DNS)" also works while the VPN is running, and the last choice is remembered.
- **Additional parameters for winget and Chocolatey** when installing. This needs the permission for the shell.
- **Drafts**: if you leave a page with unsaved input, the browser keeps it and offers it the next time you open the page. Passwords are never included.

### Changed
- **Remote control starts as large as the screen**, also from the context menu and if the window was already open.
- **The remote picture fills the window**, even if the remote screen is smaller. "Originalgröße" (original size) still shows it 1:1.
- **"Läuft" (running) is shown at the inventory for the hourly inventory too**, and when the user starts it in the agent window.
- **Output of updates** is easier to read, without repeated progress lines.
- "Jetzt inventarisieren" (take inventory now) is at the top of "Ihr Gerät" in the agent window.
- Questions always appear as a dialog of Bastion, never as a message of the browser.

### Fixed
- **"URL im Agentennetz öffnen"** only showed an empty page for the FRITZ!Box and other newer web interfaces, because scripts loaded later did not go through the tunnel. The pages stay separated from your Bastion login.
- **SSH on Windows** did not accept the password.
- **"Desktop entschlacken" (declutter desktop)** now restores all Windows effects after the session and when switched off, not only the wallpaper.
- While restarting, a device was shown as shut down. It now says "Startet neu" (restarting).
- The public key of RustDesk is hidden in the settings and can be revealed.
- Long hints in the remote control window ran over the edge. They now also stay long enough to be read.

### Security
- Went through the findings of GitHub code scanning: values in assignments and dialogs are escaped additionally, line breaks no longer reach the server log, and Bastion Connect limits the size of responses.

### Upgrade notes
- Remote control for Linux and Mac, asking, the notice and the agent window on Linux need agent 0.61.0 on the device. If you choose "Mit Abfrage", devices with an older agent cannot be reached until it is updated, because it cannot ask.
- Network scan, names in the VPN, additional parameters, "Läuft" for the hourly inventory, "Startet neu" and restoring the Windows effects need agent 0.61.2, own IP ranges in the network scan need 0.61.3. Names in the VPN and SSH need Bastion Connect 1.6.1 on your PC.
- If a Windows device still lacks effects, switch "Desktop entschlacken" on and off once in a remote session with the new agent.
- The network scan may trigger a message of the firewall or antivirus software at the customer.
- Access stays unattended after the update. New is that users see the notice while somebody is connected.
- With Wayland the login and lock screens cannot be shown, on the Mac the login window.
- The agent window stays as it was set. Where it is already on, it also appears on Linux devices with a graphical desktop after the agent update.

## [0.64.0] - 2026-12-22

Agent version: 0.60.0, Bastion Connect: 1.5.0

### Changed
- **RustDesk is only installed on request.** Switching it on in the settings now only defines server and access and installs nothing.
- **Site of a device**: the selection only lists the sites of its own customer. To move it to another customer use "Zu anderem Kunden verschieben" in the "…" menu.
- **Remote control on Macs**: the "Fernwartung" button is hidden for Macs for now because the agent cannot transmit their screen yet. RustDesk still works.

### Added
- **Agent window on the Mac too**: the icon sits in the menu bar, the window has the same sections as on Windows, still without "Fernwartung" (remote control). Users keep installing new macOS versions in the system settings, the window opens them.
- **Agent interface on every level**: globally, per customer, per site, per device and via assignments. The more specific rule wins: device, assignment, site, customer, global. If several assignments match, the higher priority counts.
- **Output while updating**: the "Updates" tab of a device shows live what the running update prints, for winget, Chocolatey, Homebrew and the Linux package managers. For Windows Update it lists every update with its result.
- **Remote control settings in the profile**: picture size, quality, frame rate, codec, hide remote cursor, declutter desktop, clipboard and original size. They apply on every computer you sign in on.
- **File browser**: Ctrl+click selects single entries, Shift+click a range.
- **Setup wizard** for user and time zone. It appears if the stack contains no admin password and asks for the code from the server log. Values in the stack work as before.
- **Settings, "Allgemein" (general)** with the time zone of the server. Without a choice `TZ` from the stack still applies.
- **Key combinations in remote control, also in a window**: with the new button in the toolbar the Windows key, Alt+Tab, Ctrl+W and similar go to the device while you work in the picture. Click elsewhere and they belong to your PC again at once. Your PC needs Windows and Bastion Connect 1.4.0 or later. With an agent from 0.60.0 it fetches the program itself. In full screen, Chrome and Edge pass the keys on without a program. Windows always keeps Ctrl+Alt+Del and Windows+L for itself, Ctrl+Alt+Del is still in the menu.
- **"RustDesk installieren" (install) and "RustDesk deinstallieren" (uninstall)** in the "…" menu of a device. For several devices both are in the device list under "Ausführen" (run). Uninstalling also works for a RustDesk that was there before Bastion, after a separate confirmation.
- **"RustDesk" in the context menu** of the device lists starts the connection.
- **RustDesk updates**: Bastion looks for new stable versions from the vendor and distributes them, by default 3 days after release. An update waits while somebody is connected via RustDesk. It can be switched off and started by hand in the settings under "RustDesk". Only devices on which Bastion installed RustDesk are affected.
- **"RustDesk" overview in the infrastructure section** with device, customer, site, ID, password, access, state and version. The ID has a copy button. Passwords are hidden and can be shown or copied one at a time, both are listed in the activity feed. This needs the new permission "RustDesk-Passwörter ansehen", after the update only full access includes it.

### Fixed
- The "Ausführen" menu in the device list was cut off at the edge of the filter bar.
- **Mac**: gateway, DNS, network cards, cores, graphics and more were missing in the overview, the time zone was wrong and new MacBooks were not recognised as notebooks.
- **Mac**: after "Sofort herunterfahren" (shut down now) the device is shown as shut down instead of offline.
- Progress indicators were repeated many times in the output of installations.

### Security
- Bastion Connect uses golang.org/x/net 0.65.0.

### Upgrade notes
- Where Bastion has already installed RustDesk, it stays and is kept up to date from now on.
- RustDesk updates and uninstalling a RustDesk that is not from Bastion need agent 0.60.0 on the device.
- The window and the complete overview on the Mac and the output in the "Updates" tab need agent 0.60.0 as well.
- The agent window stays as configured. Where it is already on for a customer, it also appears on their Macs after the agent update.

## [0.63.0] - 2026-12-22

Agent version: 0.58.0, Bastion Connect: 1.3.1

### Added
- **Agent updates via assignments**: in the settings under "Agent-Version", the new section "Reihenfolge" defines which devices get a released version when: immediately, after 1 to 30 days or only by hand, optionally only at certain times of day. This also applies when new versions are distributed automatically.
- **Hold on failure**: if a version fails on one device, devices with a waiting time do not get it for now. This can be switched off.
- **"Jetzt aktualisieren" (update now) and "Jetzt an alle" (now to all)** skip the waiting time. The list and the device page show when a device is due.
- **Assignments** have the new type "Agent-Updates" and show whether they are used for it. An assignment in use cannot be deleted.

### Upgrade notes
- Without your own order everything stays as it was.

## [0.62.0] - 2026-12-22

Agent version: 0.58.0, Bastion Connect: 1.3.1

### Added
- **RustDesk as a second way to connect**: next to "Fernwartung" the device page now has a "RustDesk" button. It opens RustDesk on your PC with ID, server and password already filled in. The agent installs RustDesk on Windows, Macs and Linux with a desktop, sets it up and reports the ID.
- **Your own or the official server**: configurable in the settings under "RustDesk", globally and per customer. A ready-made compose file for your own server is in `rustdesk/`, the steps are in the README.
- **With approval or unattended**: globally and per customer, separately for workstations and servers, and for each single device. With unattended access every device gets its own random password, which Bastion stores encrypted.
- **An existing RustDesk** is left unchanged. You choose "Übernehmen" (take over), "Vorhandenes nutzen" (use as it is) or "So lassen" (leave alone), also for several devices at once. Only what Bastion installed itself is uninstalled later.
- **Permissions "Mit RustDesk verbinden" and "RustDesk am Gerät einstellen"**: after the update only full access includes them. Every opened connection is listed in the activity feed.

### Upgrade notes
- RustDesk is off after the update. Devices need agent 0.58.0 for it.
- On a Mac, someone has to allow screen recording and accessibility for RustDesk once.

## [0.61.0] - 2026-12-22

Agent version: 0.57.0, Bastion Connect: 1.3.1

### Added
- **Search interval for new agents**: in the settings under "Agent-Version", "Paketquelle", choose how often Bastion checks GitHub, from every hour to weekly. The default remains every 6 hours.

## [0.60.0] - 2026-12-22

Agent version: 0.57.0, Bastion Connect: 1.3.1

### Added
- **Install agent updates automatically**: switch in the settings under "Agent-Version". When it is on, new versions from GitHub and from the image go to all devices without a manual release. Uploaded packages, withdrawn versions and versions that failed on a device still wait for your release. The switch is off after the update.

## [0.59.1] - 2026-12-22

Agent version: 0.57.0, Bastion Connect: 1.3.1

### Changed
- **Package source for agents**: the publisher's public key is now built in. Bastion fetches new agents from the GitHub releases without further setup. A key you entered yourself is kept.

## [0.59.0] - 2026-12-22

Agent version: 0.57.0, Bastion Connect: 1.3.1

### Added
- **"Agent-Version"** in the settings: new agents first go to selected test devices and, after "Für alle freigeben", to all others. The page shows the state of each device and why an update failed. A release can be withdrawn.
- **New agents without a new image**: Bastion fetches them from the publisher's GitHub releases and only accepts what is signed with the publisher's key. Alternatively, upload a package you built yourself together with its checksum. The web service does not restart for this. If there are several versions, the highest one applies.
- **Updates with a safety net**: from agent 0.57.0 on, the new version first starts next to the old one and must be able to sign in to the server. If it does not report within 10 minutes after the switch, the agent restores the old version by itself.
- **Permission "Agent-Versionen verteilen"**: after the update only full access includes it.
- **Free software**: Bastion RMM is now licensed under the AGPL-3.0. The source code is linked at the bottom of the sidebar, licenses of the parts used are listed in `THIRD-PARTY-NOTICES.md`. The README describes how others can run it.

### Changed
- **Device class in assignments**: "Linux" and "Server" together match Linux servers, "Linux" and "Workstation" together match Linux workstations. A Linux device counts as a server unless its device type is set to workstation. A Mac is only Mac.

### Update notes
- **Agents no longer update on their own after this update.** Agent 0.57.0 waits for its release in the settings under "Agent-Version". Agents still switch to this version without a trial run; the rollback applies from then on.
- Rules with "Geräteklasse ist gleich Server" match Linux servers again. If they should only apply to Windows, add the condition "Geräteklasse ist nicht gleich Linux".

## [0.58.0] - 2026-12-22

Agent version: 0.56.0, Bastion Connect: 1.3.1

### Added
- **Mac: services** in the "Dienste" tab with status and start type, also part of the inventory. Start, stop, restart, enable and disable work as on Windows and Linux. Services protected by macOS cannot be changed; the message then states the reason.
- **Mac: software** in the "Software" tab: apps from the application folders and everything from Homebrew. Newer Homebrew versions are shown next to them and can be installed from there or via "Ausstehende Software-Updates". Apps that belong to macOS itself are not included.
- **Mac shut down**: when a Mac shuts down or restarts in a controlled way, Bastion shows that instead of reporting it as offline.
- **Software update progress**: after "Aktualisieren" the page shows a bar across all devices and, per device, status, duration and console output. "Zurück zur Auswahl" also works while updates are running. The state survives a page reload.
- **BitLocker in Infrastructure**: every device is listed only once, with all its drives. "Anzeigen" opens the same dialog as on the device: view keys, encrypt, suspend, resume and decrypt, with the same permissions and confirmations.
- **Agent among the applications**: "Bastion RMM Agent" now appears in the software list with its version. On Windows it is also listed under "Installed apps" and can be uninstalled there with administrator rights. In Bastion it is still removed via "Gerät entfernen".

### Changed
- **Device class in assignments**: the choices are Mac, Linux, Workstation and Server. Linux devices used to count as Server here. Rules with "device class equals Server" that should also match Linux need "Linux" as well.
- **Inventory**: while it is running, the "Agent-Status" tile shows "Läuft" in blue instead of "Bereit", even if someone else started it.

### Update notes
- Services, software and shutdown detection on the Mac and the agent's own entry require agent 0.56.0.

## [0.57.0] - 2026-12-22

Agent version: 0.55.0, Bastion Connect: 1.3.1

### Added
- **Control BitLocker on the device**: the "BitLocker" dialog under "Sicherheit" now shows the live state of every drive and can encrypt it, suspend and resume protection, or permanently decrypt it. Progress is shown in percent.
- **Encrypt**: used space only or the whole drive, right away or after a restart with a hardware test. The TPM unlocks the system drive, Windows unlocks data drives automatically after startup. This requires an encrypted system drive.
- **Checked first**: TPM, Windows edition and, on servers, the BitLocker Drive Encryption feature. If something is missing, the reason is shown next to the drive. Bastion does not install anything by itself.
- **Suspend protection**: for the system drive for 1 to 15 restarts or until someone resumes it, for data drives until resumed. A notice stays at the top of the device page meanwhile.
- **Decrypt**: if a data drive still depends on the system drive for automatic unlocking, Bastion names it and does not start. Stored recovery keys are kept with their date.
- PCs that were encrypted by the manufacturer but never protected can be activated with one click.
- Infrastructure → BitLocker distinguishes suspended, encrypting and decrypting drives.

### Fixed
- When the same inventory arrived twice, storing installed updates could fail and turn the agent status to "impaired".

### Security
- Encryption only starts once the recovery key has been stored on the server and read back. If that fails, the drive stays unchanged.
- New permission "BitLocker steuern", separate from viewing keys. After the update only full access includes it. Every action is listed with its drive in the activity feed, the key never is.

### Update notes
- BitLocker can be controlled once the device runs agent 0.55.0. Please try it on a test device first.

## [0.56.0] - 2026-12-22

Agent version: 0.54.0, Bastion Connect: 1.3.1 (both unchanged)

### Added
- **"Infrastruktur" page** under "Kunden & Geräte": the stored inventory of all customers in one place, including devices that are currently offline. The submenu on the left holds software, hardware, BitLocker, services, network, and roles & features.
- **Software**: search by program and publisher, with the number of versions and devices. Expanded entries can be narrowed down by version and show customer, site and install date.
- **Hardware**: filters for RAM, manufacturer, graphics card, device class and virtualization. Columns can be chosen and reordered, including custom fields.
- **BitLocker**: protection per drive and whether a recovery key is stored in Bastion. The key itself is not part of the list. A click opens the protected dialog on the device.
- **Services** and **roles & features**: expand to the devices, for services with status and start type.
- **Network**: IP, MAC, gateway, DNS, public IP and domain per device.
- Every section has filters for customer and customer tag, templates in the user profile and a CSV export of the filtered list. The page size comes from the profile.

### Security
- Each section needs the matching permission. All lists and counts only include devices of customers for which the user has that permission.

### Update notes
- Roles and features are only available from Windows servers. Windows services that are created anew for every sign-in appear as one entry.

## [0.55.0] - 2026-12-22

Agent version: 0.54.0, Bastion Connect: 1.3.1

### Added
- **Build your own cockpit**: "Anpassen" opens an edit mode. Drag tiles by their handle (or move them with the arrow keys), remove them with the X and add more with "Kachel hinzufügen". Reset, cancel and save sit at the top. The selection applies per user in every browser.
- **66 tiles** in nine groups with search: availability, Windows updates, installed programs and packages, antivirus, failed services, storage, BitLocker, sign-ins, remote support and inventory. For most of them, a click opens exactly the devices behind the number.
- **BitLocker recovery keys**: in the "…" menu and the context menu of Windows devices under "Sicherheit". For each drive you see protection, encryption, key ID and the hidden key to show or copy. Keys arrive with the inventory and are available for offline devices too. Older keys of a drive are kept with their date.
- The agent reports antivirus with signature age, BitLocker status, failed services, and the update history on macOS and with dnf as well.

- **Agent window on terminal servers**: its own switch under Settings → "Agent-Oberfläche", global and per customer. Every signed-in user gets their own icon and only sees remote support sessions on their own screen.

### Changed
- Terminal servers now only follow their own switch, no longer the one for servers. The VPN section is not available there, because a VPN would apply to every signed-in user.

### Security
- New permission "BitLocker-Schlüssel ansehen", assignable per customer. After the update only full access has it.
- BitLocker keys are stored encrypted in the database. The browser only receives a key on click, and every time one is shown or copied this is written to the activity feed (without the key). They never appear in logs, search, exports or the agent window. Someone with a complete database backup can still decrypt them, so protect your backups.
- Removing a device also deletes its keys. The dialog says so.

### Upgrade notes
- The agent window is off on terminal servers after the update, even if the server switch had turned it on before.
- Antivirus, BitLocker and failed services need agent 0.54.0. Until the first inventory these tiles show "–".
- Bastion only starts to keep installed system updates permanently with this version. Severity and days until installation exist only for updates that were reported as pending before.
- There are no tiles yet for alerts, backup, jobs, automatic updates, CVEs and an integrity score, because Bastion has no data for them.

## [0.54.0] - 2026-12-22

Agent version: 0.53.0, Bastion Connect: 1.3.0

### Added
- **Agent window with a tray icon** (Windows): "Your device", hardware, software, tools, Windows updates, remote support and VPN, light or dark, German or English, with the customer's name, logo and colour.
- **Settings → "Agent-Oberfläche"**: a global default, and per customer either "inherits global" or its own rule, with search and customer tags. You can set the individual sections, whether it shows on servers, and whether users may install Windows updates. Changes reach connected devices immediately.
- **Remote support**: users see who is currently viewing their screen and can end the session. The technician is told so in the browser.
- **VPN in the agent window**: connections with their IP address, to copy and disconnect. The section only appears on PCs that have opened a VPN before.
- Inventory, searching for and installing updates, and ending remote support from the window are written to the audit log with the Windows account.

### Changed
- **Cockpit with more colour**: icons and tiles coloured by meaning (blue inventory, green fine, red fault, orange warning, grey neutral), the history in green, and "shut down" in the ring grey instead of blue.
- "Anpassen" in the cockpit now stores the selected tiles in your profile instead of the browser. An existing selection is taken over.
- There is only ever one icon. If a PC has both the agent and Bastion Connect, the agent now takes over. If it cannot reach the server, Bastion Connect steps in.
- When a remote session ends, the last message from the device stays visible in the browser.

### Security
- Tools open with the rights of the signed-in user, never as SYSTEM. The agent service checks every action itself, the window decides nothing.
- Updates can never be installed from the window on servers. Nothing restarts by itself.

### Upgrade note
- After the update the agent window is off everywhere. It needs agent 0.53.0 on Windows x64.
- While a VPN is active, the icon is shown even if the interface is switched off.

## [0.53.0] - 2026-12-22

Agent version: 0.52.0, Bastion Connect: 1.2.0

### Added
- **Bastion Connect for Linux** (x64 and ARM): a .deb package for Debian and Ubuntu with your server already set. SSH opens in the terminal, RDP with Remmina, FreeRDP, KRDC or GNOME Connections, whichever is installed.
- **Bastion Connect for Mac** (Apple silicon and Intel): installed with a terminal command shown in Bastion. macOS would block the unsigned program if it were downloaded in the browser.
- **Tray icon** on Linux and in the Mac menu bar, with devices, IP addresses, copy and disconnect. If the desktop does not show such icons, "Bastion Connect" in the start menu opens the same list.
- **The agent for Linux and Mac can now open VPN, SSH and RDP itself** if the device has a graphical desktop. The PC asks once the first time, as on Windows.
- Bastion offers the download that fits your own PC. The other systems are listed under "Bastion Connect" in the profile menu.

### Changed
- If the server rejects the inventory, the agent no longer drops the connection.

### Upgrade note
- On Debian with GNOME, tray icons only appear with the "AppIndicator" extension (package gnome-shell-extension-appindicator). Ubuntu includes it.
- The agent downloads Bastion Connect only to Linux devices with a graphical desktop.

## [0.52.1] - 2026-12-22

Agent version: 0.51.0, Bastion Connect: 1.1.0 (both unchanged)

### Fixed
- **Device switched between online and offline every few seconds.** The trigger was a program whose name ends with an invisible null character in the Windows registry. PostgreSQL then rejected the whole inventory, and the agent reconnected every time. The server now removes such characters from everything agents report.
- If part of the inventory cannot be saved, the device stays online and all other parts are kept. The agent status shows what is missing.

### Added
- Agent log: "Copy" button. "Download" saves exactly the lines shown as a text file with device name and time.

### Upgrade note
- Only the server changes. Agents do not need an update.

## [0.52.0] - 2026-12-22

Agent version: 0.51.0, Bastion Connect: 1.1.0

### Added
- **Several VPNs at the same time**, up to eight, to devices and into agent networks. If two customers use the same address range, the network opened later gets its own substitute addresses. Each connection can be disconnected on its own.
- The networks stay separate: the PC does not forward anything between them.
- **Icon next to the clock** (Windows) while a VPN is active. A click shows the connected devices and networks with their IP address, to copy and to disconnect. It also appears when the agent sets up the VPN.
- **Bastion Connect setup in the Bastion design**, with progress and completion in one window. The question on first use, error messages and removal look the same.
- When connecting, Bastion tells you if there is a newer version of Bastion Connect.

### Changed
- A new VPN no longer ends the existing one. Only the same target from the same PC is replaced.

### Upgrade notes
- The setup can simply be installed over an older version. Open connections end, configured servers are kept.
- With an agent, your own PC needs agent 0.51.0; it downloads Bastion Connect by itself. Windows often hides new icons behind the "^" arrow next to the clock; drag them onto the taskbar from there.

## [0.51.0] - 2026-12-22

Agent version: 0.50.0, Bastion Connect: 1.0.0 (unchanged)

### Added
- **Your own PC is recognized automatically for SSH, RDP and VPN.** A click in the "VPN" menu opens a link, which is picked up by the agent on the PC you are sitting at. Choosing "Das ist mein PC" and the code are gone.
- The first time, the PC asks once whether this was you. The question appears where the browser runs, including Remote Desktop sessions. After that, a click is enough.
- **Public IP** for devices in the same network as Bastion: the agent asks ident.me, or api.ipify.org and icanhazip.com as fallbacks. This can be turned off under settings, monitoring.

### Changed
- "Bastion Connect" now only lists the PCs you have already connected from, and the download.

### Fixed
- Linking failed with "nobody is signed in on this PC" when a different PC was chosen than the one being used.

### Upgrade notes
- Recognition and the public IP lookup require agent 0.50.0. PCs that are already linked stay linked.
- Windows PCs open bastion-connect:// links with the agent. If Bastion Connect is installed, it keeps handling them. Recognition is not available on Windows Server.

## [0.50.0] - 2026-12-22

Agent version: 0.49.0, Bastion Connect: 1.0.0 (unchanged)

### Added
- The **device overview** shows three blocks: **general information**, **network** and **hardware**. New fields include AD organizational unit, DNS host name, private and public IP, gateway, DNS servers, form factor, virtualization, CPU sockets and graphics card. Missing values are shown as "—".
- IP addresses, MAC address, gateway, DNS servers, serial number and device ID can be copied with one click.
- Linux devices report their DNS domain.

### Changed
- **Remote desktop** is no longer offered for Linux devices, neither on the device page nor in the context menu. Shell, files, SSH, VPN and the Proxmox consoles remain.
- "Registered" and "device ID" moved to the agent status tile; the architecture is on the hardware tab.

### Fixed
- For devices in a workgroup with a dot in its name, the "DNS name" column of the device list showed a wrong name.

### Upgrade notes
- The public IP is the address from which the agent connects to Bastion. If the device is in the same network as the server, the field stays empty.
- The exact system type and the domain on Linux require agent 0.49.0. Everything else also works with older agents.

## [0.49.0] - 2026-12-22

Agent version: 0.48.0, Bastion Connect: 1.0.0

### Added
- **"VPN" menu** next to "Shell starten" and in the device context menu: **SSH**, **RDP**, **VPN to the device** and **VPN into the agent network**. Traffic is encrypted through Bastion (HTTPS) to the agent. No open port and no additional software is needed at the customer's site.
- If your own Windows PC runs an agent, that agent sets up the connection. The PC is linked once, and the link is confirmed on the PC itself.
- Without an agent, the small program **"Bastion Connect"** (Windows x64) does the job. You can download it on first use and from the profile menu at the top right, which also lists your linked PCs.
- If your PC uses the same IP range as the customer's network, that network gets substitute addresses and Bastion points this out.
- Active connections are shown in the top bar and can be disconnected there. The virtual network adapter only exists while a VPN is active.
- New permissions for SSH, RDP and VPN to the device, and for VPN into the agent network. The start and end of every connection are recorded in the activity feed.

### Changed
- "Offline" is shown in red, just as "Online" is shown in green.
- **Agent status** only shows problems that exist right now, in two levels: "Agent beeinträchtigt" (impaired) and "Agent gestört" (failing). Each problem shows count, area and message. Connection errors are resolved as soon as the agent is connected again. The 24-hour summary is gone; old errors remain in the agent log.

### Upgrade notes
- SSH, RDP and VPN need agent 0.48.0 on the target device. Agents with automatic updates fetch it themselves.
- Bastion Connect is not signed yet, so Windows shows a warning when you run the setup.
- Only one VPN can be active at a time. It does not resolve names from the customer's network yet; devices are reachable by IP address. IPv6 does not go through the VPN.
- Building the image additionally downloads the Go image and the Wintun driver from www.wintun.net.

## [0.48.0] - 2026-12-22

Agent version: 0.47.0 (unchanged)

### Added
- **The web service and the agent now have separate versions.** The agent version only goes up when the agent changes. After an update of the web service alone, the agents stay as they are. Both versions are shown at the bottom left.
- Note "Neuerer Agent nötig" (newer agent required) on the device page with the features the agent is too old for. Starting one of them shows the required and the installed version.

### Changed
- If the agent has not changed, Docker can take the agent packages from its cache when building.

### Upgrade notes
- Agents on 0.47.0 do not update with this release. Older agents move to 0.47.0 on their own as usual.

## [0.47.0] - 2026-12-22

### Added
- Bastion now tells **shut down** from **unreachable**. The agent reports right before the device shuts down or restarts. A device that was shut down on purpose shows as "Heruntergefahren" (shut down) and is not a fault.
- **Warning and fault** for servers: a server that is missing without notice shows as "Offline" and "Warnung" (warning) after 5 minutes and as "Offline" and "Störung" (fault) after 10 minutes. This also applies if it does not come back after a restart. Neither appears in maintenance mode. Workstations and laptops only show as "Offline".
- Both times can be changed in Settings under **Überwachung** (monitoring). This comes with the new permission "Globale Einstellungen ändern" (change global settings).
- Switch on the device page to monitor whether a server goes offline. It is on for all servers. When it is off, the server only shows as "Offline".
- Quick filter "Störung" in the device list, a cockpit tile and a count on the customer page. The hint on the status names the time.
- Shutdowns and restarts of a device are recorded in the activity feed.

### Upgrade notes
- Only agents from 0.47.0 on Windows and Linux send the report. Older agents and macOS cannot, so a server shut down that way becomes a warning after 5 minutes and a fault after 10 minutes.
- After Bastion starts, both times start over so that agents can reconnect. If a server is shut down while Bastion itself is not running, the report is lost.

## [0.46.0] - 2026-12-22

### Added
- Rebuilt **activity feed**: time, actor, target, action, result and context, with filters for period, customer, device, class, user and tags. Every action is recorded, including failed and denied ones. Passwords and other secrets are never included.
- **Roles instead of groups**: Settings now has "Rollen & Rechte" (roles and permissions) with a list of roles and an area × role table. Every user has exactly one role.
- Full-width **users** page: change the role right in the row, status and 2FA badges, column filters, saved views, CSV export and a dialog for new users.
- **Maintenance mode** for customers and sites too. It applies to all devices below and is ended where it was set. An orange box shows the reason, the end and who set it. A fixed end time is new as well.
- **Terminal server** tab for servers with the Remote Desktop Session Host role: signed-in users with state, logon time and idle time, sign-off after confirmation.
- **Move devices to another customer**, also for several devices at once. Without a site they go to the headquarters.
- Services: set the **startup type** (automatic, automatic delayed, manual, disabled; on Linux autostart on or off).
- Server roles: "Übergeordnet" (parent) column.
- Sidebar: "Workflows" under Automation, the feature itself follows later.

### Changed
- The tabs for services, software, roles, Hyper-V, terminal server, Docker, Proxmox, updates and users show the state of the last inventory right away, even when the device is offline. "Live abfragen" fetches the current state from the device. The task manager stays live.
- "Jetzt inventarisieren" (take inventory now) no longer reloads the page. Entries stay in place and are replaced once the new inventory has arrived.
- Remote control, shell and files are greyed out while a device is offline.
- All drop-down lists use the Bastion design instead of the browser default.

### Upgrade notes
- Groups become roles on the first start. Every user keeps exactly the same permissions. "Administratoren" is now called "Administrator". Users who were in several groups get one role with the sum of those permissions, for example "Nur lesen + Techniker".
- Hyper-V, Docker, Proxmox, terminal server and updates only have a stored state once the agent runs 0.46.0 and has taken inventory once.

## [0.45.1] - 2026-12-22

### Fixed
- Remote control, files, shell, console and viewers for a device that is offline: no window with the device page opens any more. Bastion checks the current status on click and shows the message on the page you are on.
- If a window is already open and the device goes offline, reloading it shows a note with "Erneut versuchen" (try again) instead of the device page.
- The message is now red instead of green.

## [0.45.0] - 2026-12-22

### Added
- The device list's context menu is now also available on the customer page ("Devices" and "Sites" tabs) and on the site page.
- My account: **entries per page** (25, 50, 100 or 250) applies to all paged lists. A single list can still use a different value until the profile setting changes.
- Paging in more lists: devices of a customer or site, Windows updates, contacts, assignments, users, groups and a device's software. The footer appears from 26 entries on.

### Changed
- "Install agent": customer and site are searchable lists in the Bastion design, like in the assignments.
- Activity feed: shows as many entries per page as set in the profile (previously always 200).

## [0.44.0] - 2026-12-22

### Added
- Customer page: **Contacts** tab (name, position, site, email, phone, mobile, note, primary contact) and **Links** tab (web addresses for the customer, opened in a new tab).
- Customer page: **Updates** tab with "Software updates" (like the "Pending software updates" page, limited to this customer) and "Windows updates" (filters for device class, device, category and search; install selected updates on online devices right away). The agent reports Windows updates with its inventory for this.
- Customer page: **message to all devices**, optionally limited to one site or to workstations or servers. Only online devices are reached.
- Company data: logo (PNG, JPEG, GIF, WEBP up to 2 MB), base color and three free texts (Markdown) for future reports.
- Overview: pending reboots and updates, number of contacts, customer number and customer ID can be copied.

### Changed
- Customer overview and company data use blocks with icons. Sites are separate blocks with a device table and a "…" menu (edit, install agent, headquarters, delete); collapsed sites stay collapsed.
- Device and customer tables: taller rows, larger column headers, alternating row shading. Customer and site pages show the LAN address instead of the public IP.

### Fixed
- Available software updates only appeared in the cockpit and overview after the next inventory. The agent now reports the result within 30 seconds of every scan (automatic, "Scan now", after installations). Opening the "Software" and "Updates" tabs also stores the current state on the server. After an agent restart the last known state is kept until a new scan has finished.
- Windows: application updates were counted twice in the cockpit, once as a system update.
- Device page: "Take inventory now" and the other actions in the "…" menu no longer jump to the overview, the open tab stays open.

## [0.43.0] - 2026-12-22

### Added
- Device list: "…" menu with **Columns** and **Export (CSV)**.
  - "Customize columns" chooses which columns appear and in which order. The choice is stored in the user profile and applies on every computer.
  - New columns: DNS host name, customer number, contact, manufacturer, model, serial number, OS version, CPU, RAM, MAC address, domain, created, boot time, uptime, reboot required, scheduled restart, agent health, tags and notes.
  - Custom fields are added as columns automatically, grouped by category. The effective value applies (device before site before customer before default). Password fields are excluded.
  - The CSV export (semicolon, UTF-8) contains exactly the visible columns and the filtered devices.
- The device list search covers the visible columns.

## [0.42.1] - 2026-12-22

### Changed
- Device and customer lists use taller rows and a bolder name; the device list shows a server or workstation icon before the name.

## [0.42.0] - 2026-12-22

### Added
- "Pending software updates" page (/software-updates): on the left all programs from winget, Chocolatey and Homebrew with a newer version (source, device and customer count), filters for customer, search and software type, and an "online devices only" switch. On the right the affected devices with installed and available version; selected online devices can be updated directly ("install software" permission, one audit entry per device).
- Cockpit: new "pending software updates" banner that opens this page. Windows and Linux system updates are not counted there.
- The agent reports pending software updates with its inventory (at most 500 per device).

## [0.41.1] - 2026-12-22

### Fixed
- Clicking "Devices" in the sidebar (or the logo) clears the device list filters. Sorting and page size are kept.

## [0.41.0] - 2026-12-22

### Added
- Device list filter templates are now stored in the user profile instead of the browser, so they are the same on every computer. Existing browser templates are imported once on first visit.

## [0.40.0] - 2026-12-22

### Added
- New customer list: columns customer no., match code, email, phone, city, servers and workstations, customer tags below the name, tag filter, search, sorting and paging. "Add customer" asks for name, customer number and match code.
- Customer page with a header (customer number, match code, city) and tabs:
  - **Devices**: all devices of the customer with search and sorting.
  - **Overview**: master data, contact and address (edit via the pencil), state (devices offline), "at a glance", customer tags and a note.
  - **Company data**: legal name, separate imprint address, register and tax, imprint contact.
  - **Sites**: collapsible sites with headquarters badge and device table, "add site", set headquarters.
  - **Custom fields**.
- Assignments: new filter fields "customer number" and "customer tags" (with suggestions).

### Changed
- Customer data now strips control characters.

## [0.39.0] - 2026-12-22

### Changed
- "Recently used devices" are now stored in the user profile instead of only in the browser: every computer shows the same list, pinning and removing apply everywhere. Only device IDs are stored; name and site are read fresh from the database, and only devices the user may view appear. The old list from the browser is imported once on first load.
- Database: new column users.recent_devices_json (migration runs on start).

## [0.38.2] - 2026-12-22

### Fixed
- The "Full access" badge on users and groups was a large round block: the style of the logo at the top left (class "brand") also applied to brand-coloured badges. It now only applies to the logo.

### Changed
- Install tokens are no longer in the administration submenu, only in the sidebar.

## [0.38.1] - 2026-12-22

### Changed
- Scrollbars are thin (6 px), subtle and without arrows, in the sidebar and in every scrollable area. The sidebar reserves the space so nothing shifts.

## [0.38.0] - 2026-12-22

### Added
- Install tokens: multi-select with checkboxes (also by clicking the row; the header checkbox selects all visible). The bar next to the search revokes all selected active tokens or removes all selected invalid ones at once, each after confirmation. Only tokens the user may change can be selected.

### Fixed
- The token table's column headers no longer wrap.

## [0.37.0] - 2026-12-22

### Changed
- Administration with a submenu on the left: custom fields, users, groups & permissions and install tokens now share an "Administration" page with its own navigation. Only areas the user has permission for appear. The area header is shown as a card next to it.
- Profile at the top right of the header: initials, name and role, with a menu for "My account" and "Sign out". The sidebar footer now only holds "Install agent" and the version.
- Sidebar larger and more clearly structured: wider, larger text and icons, section headers with a coloured icon tile and divider, items indented along a guide line.

## [0.36.0] - 2026-12-22

### Added
- Custom fields: the number in the "Values" column is clickable and lists all customers, sites and devices with a value set, with level, parent, value and change time. Tabs All/Customers/Sites/Devices, search, clicking a row opens the target. Passwords appear as dots only; targets of customers the user cannot see are only counted.

## [0.35.1] - 2026-12-22

### Fixed
- Install tokens: the column filters for customer, site and status are small icons next to the column name again. Since 0.26.0 the device list's filter popover shared the class name and turned them into large boxes with a horizontal scrollbar.
- The filter menu at the right edge opens to the left instead of being cut off.

## [0.35.0] - 2026-12-22

### Added
- Users tab on Linux: root is now listed (built-in account, always admin, cannot be deleted). Servers without accounts from UID 1000 used to show an empty list.
- Proxmox hosts additionally list the users of the Proxmox web interface (e.g. name@pve, name@pam), marked "Proxmox". Admin = Administrator role on "/" (directly or via a group). Enable, disable and delete use pvesh; passwords can be set for users in the pve realm. root@pam cannot be deleted or disabled.
- Remote control: new button "Type clipboard as keystrokes" and an "As keystrokes" option in the send-text dialog. The agent presses real keys according to the device's keyboard layout (with Shift and AltGr), so the text also reaches a Hyper-V console (vmconnect). Up to 10,000 characters.
- Proxmox VM console: the same button types the clipboard into the VM via VNC. Without clipboard read permission a field opens to paste the text.

## [0.34.0] - 2026-12-22

### Added
- Device list: right-clicking a device opens a menu with view screen, file explorer, shells (Windows: cmd, Windows PowerShell, PowerShell 7; Linux/macOS: bash, sh), wake (Wake-on-LAN, offline only), URL in agent network, event viewer and registry editor (Windows), set maintenance mode, open device and open in new tab. Only actions permitted for the device's customer appear; actions needing an online device are greyed out when offline. Shift + right-click shows the browser menu.
- Device page: /devices/{id}?open=wake-dialog or ?open=maintenance-dialog opens the dialog directly.

### Fixed
- Rule editor: opened lists in the filter are no longer cut off at the bottom of the card.

### Notes
- Run script, new job, SupRemo and BitLocker key are missing from the menu until Bastion has these features.

## [0.33.0] - 2026-12-22

### Changed
- Drop-down menus such as "Templates", "Run", "Start shell" or "…" close when clicking elsewhere and with Esc.

## [0.32.0] - 2026-12-22

### Changed
- Rule editor: for "is one of" and "is none of" the values appear as chips with × inside the field, followed by the input. The suggestion list only shows values not yet chosen. Enter or comma adds the typed value, backspace removes the last one.
- Rule preview: the "Recalculate" button is back in addition to the automatic recalculation on every change.

## [0.31.0] - 2026-12-22

### Changed
- Rule editor: the dropdowns in filter conditions (field, comparison, custom field and choice values such as yes/no, rule or choice entries) look like the customer selection and are searchable. Typing shows only matching entries, arrow keys and Enter select, then the cursor moves to the next input of the condition. A new condition puts the cursor straight into the field.

## [0.30.0] - 2026-12-22

### Added
- Custom fields: new type "Password". The value is stored encrypted, shown masked and can be revealed with the eye icon (masked again after 30 seconds). Anyone who may edit the customer or device may reveal it; this is logged in the activity feed, the password itself never. Passwords have no default value and cannot be used as assignment filters.

### Changed
- Custom fields on customers, sites and devices: values can only be changed after clicking the pencil (or double-clicking the row) and are saved with the check mark (Enter), × or Esc cancels. Yes/no is a switch and afterwards shown as a YES or NO badge. The table shows the type and time of the last change; the bin removes the own value so the inherited one applies again.

## [0.29.0] - 2026-12-22

### Added
- Custom fields (Administration › Settings): create fields globally with category, technical name, display name, type (text, number, yes/no, choice, date), target (customer, site or device), platform (for device fields), input mask (regular expression, for text), default value and description. Categories can be created, renamed and deleted; the field list has a tab per category.
- Custom field values on customers, sites and devices (new device tab "Custom fields"). A field can be set on its target and every level above it; the more specific value wins: device over site over customer over default. The table shows which value applies without an own value and where it comes from. New permission "Manage custom fields", changes appear in the activity feed.
- Assignments, new filter fields: is laptop, role / feature, AD organizational unit (OU), assignment name (device is a member of another rule with a matching name) and custom fields (comparisons depend on the field type, before/after for dates).
- Agent: reports roles and features (Windows Server), whether the device is a laptop (Windows, Linux via chassis type, macOS) and the AD organizational unit (Windows in a domain). The "Roles" tab shows the stored list even when the device is offline.
- Rule editor: while typing a value a list suggests matching values from your devices (applications, services, roles, operating systems, manufacturers, models, OUs, tags, customers, sites, rule names, custom field values). For "is one of" the part after the last comma is completed.
- Rule editor: type selection with coloured label and description per type, new type "Maintenance mode". "Used in" shows "Evaluated by" with coloured areas.

### Changed
- Rule editor: AND and OR are always coloured, the selected one bright, the other dimmed.
- Rule editor: customer and site selection with search inside the field, check marks in the list, arrow keys, "clear selection" and backspace to remove. The list stays open while selecting. Turning on "All customers" or "All sites" clears the selection below.
- Rule editor: the preview recalculates instantly on every change, the "Recalculate" button is gone.
- The agent is now only available via "Install agent" at the bottom left. The "Agent packages" page and the button in the device list are gone; "Agent for this site" opens the dialog with the site preselected. Old links to /install open the dialog.

### Notes
- Network device category is still missing as a filter field: Bastion does not manage network devices (SNMP) yet.
- Checks and alarms are paused.
- Database migration: new device columns (laptop, OU, roles) and tables for custom fields. Runs automatically on start.

## [0.28.0] - 2026-12-22

### Added
- Assignments (Automation › Assignments): rules select devices, later used by check packages, jobs and patch policies. The list shows name, priority, type, usage and active, with search, type filter, duplicate, delete, and activate, deactivate and delete for selected rules. "New rule" only asks for the name and then opens the editor.
- Rule editor: name, priority (0–1000, default 100), type (Patch, Monitoring, Job, Antivirus, All), active, "All customers" or a customer selection and, with exactly one customer, its sites. At the top "Used in" and "Affected devices", at the bottom a preview "x of y devices matched" with search that is recalculated on every change.
- Filter with arbitrarily nested groups, each with AND or OR. Conditions and groups can be deleted and moved by drag and drop on their handle, also into other groups. A group cannot be dropped into itself.
- Filter fields: device name, device class, operating system, manufacturer, model, virtual machine (detected from manufacturer and model), application, software with version, service name, domain/workgroup, device ID, device tags, customer name, site name and member of rule. Comparisons: is (not) equal, is one/none of, contains (not), starts (not) with, ends (not) with, is (not) empty; for versions at least, at most, newer than and older than.
- New permissions "View assignments" and "Edit assignments". Creating, changing, duplicating and deleting is written to the Activity Feed.
- Everywhere in the UI, clicking a free spot of a table row opens the entry (devices, customers, sites, users, groups, assignments). Ctrl or middle click opens a new tab. Checkboxes, links and buttons keep their function.

### Notes
- Check packages exist as a tab and come with checks in the agent. Until then nothing uses the rules yet.
- Not yet available as filter fields: is laptop, network device category, role/feature, AD organizational unit, customer number, customer tags, customer armed and custom fields. Bastion does not collect data for them yet. For the same reason "Customers by tag" is missing.

## [0.27.0] - 2026-12-22

### Added
- Cockpit (Overview › Cockpit): greeting, "Updates pending" bar (system and application updates, click shows the devices), tiles for total devices, online devices with history, servers offline, clients offline, customers, agent impaired, in maintenance, new devices and removed devices (30 days). The tiles open the matching filtered device list. Plus the heartbeat history of the last 24 hours with average and table, and the status distribution as a ring. "Customize" hides tiles (stored in the browser). Only what the user may see is counted.
- Agent: searches for updates in the background every 12 hours and reports the count with the inventory. On Windows, Windows updates and application updates (winget, Chocolatey) are counted separately, on Linux and macOS the package updates.
- Device overview: quick filter "Updates pending" and a "↑ count" badge in the Agent column.
- File browser, properties: permissions as a table with account, rights and type (allow/deny, inherited). On Windows the ACL, on Linux and macOS owner, group and rwx, on Linux also POSIX ACLs (getfacl). With the "Edit files" permission, "Read-only" and on Windows "Hidden" can be changed; this is written to the Activity Feed.

### Changed
- Folder properties compute the size only on click ("Calculate size"), so the dialog opens right away.

## [0.26.0] - 2026-12-22

### Added
- Rebuilt device overview: quick filters "Workstations only", "Servers only", "Online only", "Agent problems" (outdated agent, repeated errors or being removed) and "In maintenance", each with a count. Plus a search across all columns, filters for customer/site and device tag, and "Reset filters".
- Table with the columns Name (with tags), Customer, Site, Last user, Class, Status, Operating system, IP address, Agent and Last heartbeat. Clicking a column header sorts, the funnel icon filters by value. Page size and paging at the bottom. Clicking a tag filters by it.
- Actions for selected devices: remove (optionally uninstalling the agent, confirmed by typing the confirm word), maintenance mode, add or remove tags, change site and "Run" (inventory, update agent, restart now, shut down now). Every device is checked against the permissions for its customer, everything is written to the Activity Feed.
- "Templates" save the current filters under a name (in the browser). Filters and sorting are kept for the next visit.
- "Users" tab: when the device is offline it shows the users from the last inventory with a timestamp, like the services. Changes need the device online again. Users are sent with every inventory, on domain controllers the AD users (at most 2,000).
- Device page: "2 of 4" at the top right steps to the previous or next device of the filtered list.

### Changed
- Every 15 seconds the list now reloads only its data instead of the whole page. Selections are kept.

### Notes
- Not included yet: "Checks" column and filter, customer tags, "Set custom field" and "Add network device". They come with checks and the other features.

## [0.25.0] - 2026-12-22

### Added
- Global search: Ctrl+K (Cmd+K on a Mac) or the magnifier at the top right opens a search window over the dimmed page. Empty, it shows "Jump to" with the available areas; while typing it lists devices (name, last user, serial number, public IP, with an online dot), customers, sites, users and groups. Only what the signed-in user may see appears. Arrow keys and Enter pick a hit, Ctrl+Enter opens it in a new tab.

### Changed
- Confirmations and inputs now appear as a dialog in the Bastion design instead of a browser window, on every page and in the popup windows (file browser, registry, remote control). Dangerous actions get a red button with the matching verb, e.g. "Delete" or "Revoke".

## [0.24.0] - 2026-12-22

### Added
- Wake-on-LAN: instead of sending right away, a "Send via" dialog opens. It lists every device of the customer that is online right now, grouped by site, including other sites. "Automatic" works as before (devices at the same site or in the same network).
- When a device at another site sends, the magic packet also goes directly to the target's last reported IP addresses and their /24 broadcast.

### Notes
- Across sites the packet only arrives if routers or the VPN forward directed broadcasts (UDP 9/7) into the target network.
- The server only accepts senders of the same customer (or the same public IP) that are online.

## [0.23.0] - 2026-12-22

### Added
- "Install software" dialog: the install icon opens a detail view with "Version" (default "Latest", otherwise a list of available versions for winget, Chocolatey, apt, dnf and zypper) and "Run as" (default "System (service account)", for winget also "Logged-in user" with a per-user install).
- "Running and finished installations": every install, update and uninstall shows its package manager, status (spinner, check mark or cross) and the console output, live. The output can be expanded and collapsed, finished entries can be removed. Several jobs run one after another. When a job finishes a notification appears in the top right, even with the dialog closed.
- "Software" tab: the "Update" column shows "↑ new version" with an "Update" button that installs the update right away and shows the output. Apps recognised by winget or Chocolatey get a badge under "Source". The column now also exists on Linux and macOS.
- Device page header: a pending restart shows the badge "Restart pending", the reasons appear on hover.

### Changed
- "Update" in the "Updates available" list starts without asking.

### Notes
- "Logged-in user" (winget in the session at the screen) is not yet tested on real Windows. Tested: detail view, versions and output with apt.

## [0.22.1] - 2026-12-22

### Fixed
- "Install software" dialog: the progress bar during an installation was about 240 pixels tall instead of a thin strip. It is now thin and moves back and forth while the job runs.

## [0.22.0] - 2026-12-22

### Added
- "Docker" tab on Linux devices with Docker: containers with status, image, ports, CPU and RAM, compose project and health. Start, stop, restart, pause and unpause. Logs with selectable line count and follow mode.
- "Proxmox" tab only on Proxmox VE hosts: VMs and containers (LXC) with status, CPU, RAM, disk, uptime, tags and templates. Start, shut down, power off, reboot, suspend and resume. Create, roll back and delete snapshots. A Proxmox host with Docker shows both tabs.
- VM consoles: Proxmox VMs in their own window via noVNC (the agent opens a one-time access via vncproxy), Proxmox containers as a terminal (pct enter). Hyper-V: the "Console" button starts vmconnect on the host and opens remote control.
- "Install software" dialog in the "…" menu: one tab per package manager with search, "Install", "Updates available" with "Update" and uninstall. Windows: winget and Chocolatey. Linux: apt, dnf, zypper or pacman, whichever is present. macOS: Homebrew (formulae and apps).
- Without a package manager the dialog shows "No package manager on this device" with "Install now": Chocolatey (official script), winget (official GitHub release, Windows 10 1809 / Server 2019 or newer), Homebrew (official .pkg from GitHub, owned by the logged-in user).
- Windows updates also via winget and Chocolatey: the list shows "Installed: old → new" and an "Update" button per row. The "Software" tab has an "Update" column.
- Linux updates also with zypper and pacman, macOS updates with Homebrew.
- New permissions (only administrators have them right away): view/control Docker, view/control/snapshots/console for Proxmox, Hyper-V console, install software.

### Changed
- Messages now appear as notifications in the top right instead of a bar above the page. They slide in from the right, stack below each other, show the device name as title on the device page, have a coloured edge (green for success, red for errors) and an X to close. They disappear after 5 seconds (errors after 8) and stay while the mouse is over them.
- After "Inventory now" the device page reloads the new data by itself after a few seconds (not while a dialog is open or something is being typed).

### Notes
- noVNC 1.7.0 (MPL-2.0) is included unchanged under wwwroot/lib/novnc.
- Not yet tested on real systems: Proxmox (tested with a mock pvesh and a VNC server), Hyper-V console, winget, Chocolatey, zypper, pacman and Homebrew. Tested: Docker, apt.
- winget runs as SYSTEM and only sees machine-wide installs. Homebrew runs as the owner of the brew installation because brew refuses root. On Arch "Update" means a full system upgrade (pacman -Syu).

## [0.21.0] - 2026-12-22

### Added
- Extended "Hardware" tab: "Firmware & mainboard" with CPU, logical and physical cores, CPU sockets, architecture, BIOS vendor, version and date, mainboard vendor, model and serial number plus the graphics card. New tables "Network adapters" (type, status, MAC, IPv4 and IPv6, gateway, DNS servers, speed, DHCP, metric, primary adapter marked), "Memory" (slot, capacity, type, speed, manufacturer, part number) and "Monitors" (resolution, refresh rate, manufacturer, connection, serial number, diagonal). All tables are sortable. The data comes with the inventory.
- Local users can be deleted (not the built-in accounts, the home folder is kept).
- Creating a user and resetting a password offer "Password never expires", also for AD users on domain controllers. The list marks such accounts.

### Changed
- Linux devices always count as servers (still changeable via "Device type" in the "…" menu).
- On Linux "Start shell" only offers bash and sh, no PowerShell 7.
- The "Install agent" dialog only asks for the validity in days (0 = unlimited, otherwise 1 to 365). The field for a maximum number of devices was removed.
- The "Agent packages" button on the "Install tokens" page was removed.

### Notes
- Memory modules on Linux only if dmidecode is installed.
- The Windows hardware data (WMI, monitor EDID from the registry) has not been tested on real Windows yet.
- New columns in agents, the migration runs automatically on start.

## [0.20.0] - 2026-12-22

### Added
- "Users" tab: local users with full name, status, admin rights, last password change and last logon. Create users (with password generator, optionally as administrator, change password at next logon), reset passwords, grant or revoke admin rights, enable and disable. On Windows and Linux.
- On domain controllers the tab shows the AD users instead, with organizational unit, lockout status and domain admins. Passwords can be reset there (optionally with change at next logon), locked accounts unlocked and accounts enabled or disabled.
- "Updates" tab: available updates with KB number, category, severity and size plus the history of installed updates. Scan and install all or selected updates with progress; notice for pending reboots and the update source (WSUS, Microsoft Update). Windows via the Windows Update service, Linux via apt or dnf.
- Software and services now come with the inventory and are stored on the server. The "Software" tab is therefore shown immediately, also for offline devices. "Reload" fetches the list directly from the device, and it refreshes itself after an uninstall. "Services" still shows live data while online and the last inventory while offline.
- Software: new column "Scope" with "Machine" or "User NAME". If an application is installed for several users, each user gets their own row. Users who are not signed in are included. The install path is shown below the name.
- New "Install tokens" page: all tokens with prefix, customer, site, system, expiry, uses and status. Search, sort, filter by customer, site and status, paging, revoke, delete and "Remove invalid". "Create token" opens the "Install agent" dialog.
- Tokens can be unlimited (0 days) and limited to a maximum number of devices.
- The former install page is now called "Agent packages".
- "Audit log" is now called "Activity Feed" and sits at the top under "Overview".
- New permissions "View local users", "Reset passwords", "Manage local users", "View updates" and "Install updates". All actions are recorded in the Activity Feed, passwords never.

### Fixed
- The "Install agent" dialog closed after a few seconds on the device list because of the automatic reload. The list now only reloads when no dialog is open and nothing is being typed.
- The sidebar no longer scrolls away with the page.
- Long uninstalls no longer abort after 45 seconds, they keep running in the background.
- Long commands in the install dialog wrap instead of being cut off.

### Notes
- Only administrators (full access) have the new permissions at first.
- The software list fills once an agent with 0.20.0 has reported its next inventory. Until then it is fetched live as before.
- New columns in install_tokens and agents, the migrations run automatically on start.
- Not yet tested on real Windows and domain controllers (users, AD, Windows Update, profiles of signed-out users).

## [0.19.0] - 2026-12-22

### Added
- "Software" tab: all installed applications with version, publisher, install date, size and source (MSI or setup, 32/64 bit), including per-user installs of signed-in users. Search, filter, sort and silent uninstall (MSI via msiexec, otherwise the vendor's quiet uninstall command). On Linux the dpkg or rpm packages (read only).
- "Roles" tab (Windows Server only): installed roles, role services and features, filterable by type.
- "Hyper-V" tab (only when the role is installed): all VMs with state, CPU, memory, uptime and checkpoints. Start, shut down, turn off, pause, resume and save. Clicking a VM opens a detail dialog with "Overview" (system with guest OS and FQDN, generation, configuration version, integration services, automatic start action; processor; memory incl. dynamic memory; network with switch, IPs, MAC and VLAN; disks with type, size and usage) and "Checkpoints" (create, restore, delete).
- "Install agent" at the bottom of the sidebar: dialog with operating system, customer, site and token lifetime (1 to 365 days). "Download installer" returns a ready script, "Show script" shows the one-liner, script URL, token, server and the full script. The script downloads the matching agent, verifies its SHA-256 checksum, enrolls the device at the chosen site and sets up the service. On Windows it requests missing administrator rights via UAC.
- Time-limited install tokens are bound to their site. The "Install tokens" page lists all valid tokens with expiry and number of enrolled devices; they can be revoked there.
- Sidebar regrouped into "Overview", "Customers & devices", "Automation" and "Administration". Groups can be collapsed, and the arrow on the edge shrinks the whole sidebar to icons. Planned areas are already listed and marked "coming".
- "Recently used devices" in the sidebar, with pin and remove (stored in the browser).
- The "Availability" card can be collapsed with the arrow on the right; the browser remembers the state.
- New permissions "View software", "Uninstall software", "View roles and features", "View Hyper-V", "Control Hyper-V" and "Manage Hyper-V checkpoints". Uninstalls, VM actions, checkpoints and install tokens are written to the audit log.

### Notes
- The new permissions are granted to administrators (full access) only. Assign them to other groups under Users → Groups.
- The "Roles" and "Hyper-V" tabs appear once an agent running 0.19.0 has reported its next inventory (hourly and on every connection, immediately via "Jetzt inventarisieren" in the "…" menu).
- New table install_tokens; the migration runs automatically on startup.

## [0.18.0] - 2026-12-22

### Added
- Device page with a tab bar. New tabs "Task manager" and "Services", shown depending on permissions.
- Task manager (live, every 2.5 seconds): CPU, memory, disk and network load with history, all processes with PID, CPU share, memory, user and session. Sort, filter, pause and end processes. Critical Windows processes (csrss, lsass, winlogon …) and the agent itself cannot be ended.
- Services: all services with display name, status, start type (including "automatic (delayed)") and PID, filter by status and start type, start, stop and restart. On Linux via systemd. The Bastion agent itself cannot be stopped there.
- New permissions "view task manager", "end processes", "view services" and "control services". Ending processes and service control are audited.

### Changed
- Device types: Bastion only distinguishes server and workstation. Laptops count as workstations, including devices already reported and "change device type".

### Notes
- Only administrators (full access) have the new permissions at first. Assign them to other groups under Users → Groups.

## [0.17.1] - 2026-12-22

### Changed
- File browser: entries are selected only with the checkbox at the front of the row (Shift+click selects a range). Clicking the row no longer selects, double-click still opens. Right-click on an unselected row applies to that row only.
- The action bar is always shown ("nothing selected", actions greyed out) so the list does not jump when selecting.

## [0.17.0] - 2026-12-22

### Added
- Device page right column after the template: agent status shows "Agent OK" or "Agent reports errors" with the time of the last report, recurring warnings and errors from the agent log (at least 3 times in 24 hours), the installed agent with the Windows Update setting (e.g. "automatic updates blocked", "notify only", "update service disabled") and inventory with status "ready" or "overdue" and last run.
- "Restart status" card: pending restart (Windows Update, Windows components, file rename operations, rename; on Linux /var/run/reboot-required), next scheduled restart and last boot.
- "Contact" card: fixed contact person chosen from Bastion users, changes are audited.
- Storage: on Windows also partitions without a drive letter (EFI system partition, recovery partition, other volumes) with SYSTEM and SSD markers and file system. Labelled drives show the label with the drive letter below.

### Notes
- The new details arrive with the next inventory after the agent update (within an hour or via "Inventory").
- Database migration `DeviceSidebar` (columns `health_json`, `contact_user_id`), applied automatically on start.

## [0.16.0] - 2026-12-22

### Added
- File browser context menu: Open, Download (folders and multiple selections as ZIP), Storage analysis, Copy, Cut, Paste, Copy to …, Move to …, Compress to ZIP, Rename, Copy path, Properties, Delete. Right-click on empty space: Paste, New folder, Reload, Storage analysis, Copy path, folder properties.
- Multi-select with checkboxes, Ctrl+click and Shift+click, "select all" in the table header. The action bar shows "N selected" with Download, Copy, Cut, Copy to, Move to, Compress to ZIP, Delete and Clear selection.
- Copy and move directly on the device. Duplicate names get " - Kopie", " - Kopie (2)" like in Explorer. A folder cannot be copied into itself.
- Storage analysis: size of all subfolders and files as bars, sorted by size, click to drill down.
- Properties: size, number of files and folders, dates, attributes and owner.
- Keyboard in the file browser: Ctrl+A, Ctrl+C, Ctrl+X, Ctrl+V, Del, F2, Enter, Backspace (folder up), Esc. Ctrl+V with files from Explorer still uploads.
- Remote desktop: "Hide remote mouse pointer" option in the gear menu. The device's pointer is not drawn into the picture; it stays visible on the device.
- Bastion can be installed as an app (Chrome/Edge: icon in the address bar or menu → "Install app"). From the app, remote desktop, shell and files open as their own windows without an address bar.

### Changed
- Remote desktop: slimmer top bar, the hint text below the picture is gone.
- Copy, move, compress and ZIP downloads are written to the audit log.

### Fixed
- URL in the agent's network: interfaces like Synology DSM, QNAP and Proxmox stayed blank or hung at "Loading…". In the tunnel's sandboxed view, JavaScript cookies and the browser's local storage are blocked, so the scripts aborted. Both are now replaced by a stand-in bound to the tunnel.

### Notes
- WebSockets still don't pass through the tunnel, e.g. for the VM console (noVNC) in Proxmox.
- Local storage inside the tunnel only lasts while the tunnel window is open.

## [0.15.0] - 2026-12-22

### Added
- PowerShell 7 and ffmpeg are bundled: both live in the server image (portable PowerShell 7.6, ffmpeg as an LGPL build without x264, ffmpeg.exe only) and Windows agents fetch them in the background after install or update when missing. Signed and verified like agent updates, stored in the agent folder (`tools\`), removed with the agent. Until PowerShell 7 is there, "PowerShell 7" starts Windows PowerShell with a notice. With ffmpeg, remote desktop also offers VP9 and AV1.
- Remote desktop with one window per monitor: dragging with the mouse button held beyond the picture's edge continues on the neighbouring monitor, e.g. to move a window to the other monitor. When the mouse enters the other monitor window, it gets the keyboard as well.

### Changed
- Availability timeline: short interruptions under 2 minutes (reconnect after update, network change, server restart) count as online. A continuously reachable device now shows as one period instead of many pieces.
- Inventory once per hour instead of every 15 minutes (still also on every connect and via "Inventory").
- Shell menu: "cmd" is now called "Command Prompt (cmd)" ("Eingabeaufforderung (cmd)").

### Fixed
- URL in the agent's network: redirects to another host (e.g. google.de → www.google.com or http → https) left the tunnel and the frame showed "refused to connect". Other hosts now continue within the same tunnel, as do absolute links, images, stylesheets and fetch calls to them.

### Notes
- PowerShell 7 and ffmpeg make the server image about 300 MB larger. The first build downloads both from GitHub, later builds use the cache.
- JavaScript jumps to a foreign host (`location.href = "https://…"`) cannot be intercepted and still leave the tunnel.

## [0.14.0] - 2026-12-22

### Added
- Remote desktop: video codecs H.264, VP9 and AV1 in addition to JPEG. Pick them in the gear menu under "Codec": "Automatic" uses H.264, then VP9, then JPEG. The browser decodes with WebCodecs (Chrome, Edge, Firefox 130+, Safari 16.4+). Video needs only a fraction of the bandwidth for moving content; after motion stops the picture is refined for about one more second.
- Bitrate levels: automatic (by resolution and frame rate) or fixed 1, 2, 4, 8, 16, 30 Mbit/s. A fixed bitrate is a real upper limit, JPEG included.
- Windows agent: H.264 via the built-in Windows encoder (Media Foundation), no extra software. VP9 and AV1 (and H.264 on Linux/macOS) use ffmpeg if present on the device (in PATH or via the BASTION_FFMPEG environment variable).
- The status line shows the active codec. Unavailable codecs are marked in the menu with the reason ("not on the device" / "not in the browser").

### Notes
- If a codec fails on the device or in the browser, the session falls back to JPEG on its own and shows a notice.
- The Media Foundation H.264 path is not yet tested on real Windows (tested here on Linux with ffmpeg and the test pattern). If it fails, the JPEG fallback kicks in.

## [0.13.0] - 2026-12-21

### Added
- Remote desktop: transfer files without leaving the window. Drag files onto the screen, paste them with Ctrl+V (files copied in Explorer) or pick them with "Upload files": they land on the signed-in user's desktop or in the chosen folder. "Files" side panel with a folder list; double-click downloads a file from the device (browsers cannot put files into the local clipboard).
- Remote desktop: "Each monitor in its own window" in the gear menu. Every further monitor of the device opens in its own window; with the window management API of Chrome/Edge directly on your other screens. The mouse simply moves over when you move it into the next window. Title and badge show which monitor it is.
- Ctrl+V now uses the browser's paste event: text arrives without a permission prompt, copied files are transferred.

### Notes
- Uploading requires the "edit files" permission, the side panel "view files". Transfers are written to the audit log like in the file browser.

## [0.12.0] - 2026-12-21

### Added
- "Open URL in agent network" (in the "Start shell" menu): open web interfaces of devices in the agent's network, such as routers, printers, NAS or UPS, in their own window. The agent fetches the pages and sends them through the relay; nothing needs to be opened up on the device. Address bar with recently used targets, reload and open in a separate tab.
- Links, redirects, forms, stylesheets, fetch/XMLHttpRequest and device cookies are rewritten to the tunnel, so logins on the device work. Certificate errors of devices (self-signed) are ignored.
- Isolation: device pages run in a sandbox with their own origin and cannot reach the Bastion login. Bastion cookies are never forwarded to the device. Access only via a random token in the address; the tunnel closes after 15 minutes without use, after 8 hours at the latest, or with "Close".
- New permission "open URL in agent network"; every tunnel is written to the audit log with its target.

### Known limitations
- WebSockets are not forwarded yet (some interfaces will not show live data).
- Pages that build addresses in JavaScript from fixed host names may bypass the tunnel.

## [0.11.0] - 2026-12-21

### Added
- Remote shell is now a real terminal like a local PowerShell: prompt, cursor, colours, tab completion, history with arrow keys, Ctrl+C cancels the running command, full-screen programs work. Windows uses the pseudo console (ConPTY, Windows 10 1809 / Server 2019 or later), Linux/macOS the `script` tool; the browser uses xterm.js. Ctrl+C with a selection or right-click copies, Ctrl+V or right-click pastes.
- Gear menu in the terminal: switch shell, font size and, on Windows, "run as" SYSTEM or as a signed-in user (choice when several users are signed in).
- Device page: "Start shell" drop-down with cmd, Windows PowerShell and PowerShell 7+ (pwsh), plus Event Viewer and Registry Editor. "Open URL in agent network" is already listed and will follow.
- Event Viewer (Windows) in its own window: Windows logs and application/service logs, filter by level, event ID and text, load older entries, details with the message text.
- Registry Editor (Windows) in its own window: tree, type a path directly (HKLM\… works too), create, edit and delete values of all common types, create and delete keys.
- New permissions: "event viewer", "view registry" and "edit registry". Opening and every change are written to the audit log. The default "Techniker" group gets the event viewer on new installations.
- File browser: single click selects, double-click opens the folder or downloads the file. Hidden and system files are hidden by default and can be shown with the eye icon at the top right or the hint above the list.

### Changed
- Pressing F5 in remote desktop, remote shell and file browser starts a new session in the same window instead of jumping back to the device page.
- Agent log: very long output is cut to the last 200,000 characters so the reply always arrives.

## [0.10.0] - 2026-12-21

### Added
- Remote shell in its own window: PowerShell or Command Prompt (Windows, as SYSTEM), bash or sh (Linux/macOS, as root). Command history with ↑/↓, multi-line input with Shift+Enter, "cancel" or Ctrl+C restarts the shell. No terminal emulation: interactive or full-screen programs do not work.
- File browser in its own window: browse drives and folders, filter, download files (up to 2 GB), upload (button, drag and drop or Ctrl+V with copied files, up to 4 GB), create folders, rename, delete. Uploads are written under a temporary name first. Transfers show progress.
- New permissions: "remote shell", "view files" (read and download only) and "edit files". Without "edit files" the server filters out write requests. Shell start, downloads, uploads, renames and deletes are written to the audit log.
- Remote desktop: frame rate now also 60 and 90 fps (GDI capture currently manages about 20–40 on a full screen).

## [0.9.1] - 2026-12-21

### Fixed
- Remote desktop: after disconnecting, "declutter desktop" (black background, no animations) and a changed screen resolution stayed active. The agent killed the session helper before it could restore them. It now closes the connection first and waits up to 5 seconds for the helper to restore everything.

## [0.9.0] - 2026-12-21

### Added
- "…" menu on the device page: inventory now, restart now, shut down now (both with delay and a note for users), Wake-on-LAN, schedule restart, notify user, update agent now, fetch agent log, change device type, set time zone, move to another customer, maintenance mode and remove device.
- Scheduled restart: the server triggers it at the chosen time and warns signed-in users two minutes before. If the device is offline it is retried for up to one hour. Notice with "cancel" on the device page.
- Wake-on-LAN: another online device at the same site (or with the same public IP) sends the magic packet into the local network.
- Notification: message box for all signed-in Windows users (Windows Home too), on Linux to all terminals.
- Agent log: the agent keeps the last 2000 log lines in memory. Viewer with download on its own page.
- Maintenance mode with duration and note, shown on the device page.
- Hardware tab: network adapters with MAC and IPv4 addresses (the agent now reports them in its inventory).
- New permissions, restrictable per customer: request inventory, restart and shut down, send notification, change device settings, maintenance mode, update agent, fetch agent log. All actions are written to the audit log. Existing groups do not get the new permissions automatically, full access covers them.

### Not possible yet (marked "folgt" in the menu)
- Install software, new job, run script and run all checks: software deployment, jobs, signed scripts and checks are still missing.
- BitLocker recovery keys and third-party remote tools are not planned.

## [0.8.0] - 2026-12-21

### Added
- Remote desktop: settings panel behind the gear icon with transfer size (original, up to 1080p/720p/540p), quality, frame rate, monitor selection, target session, original size 1:1, screen resolution on the device (restored on disconnect) and "declutter desktop" (wallpaper and animations off, also restored). The browser remembers the settings.
- Remote desktop: two-way clipboard. Ctrl+V pastes the local clipboard on the device, anything copied on the device lands in the local clipboard.
- Remote desktop: menu with key combinations (Ctrl+Alt+Del, Ctrl+Shift+Esc, Windows key, Win+R/E/D/X, Alt+Tab, Alt+F4, Ctrl+Esc, Print, Win+Shift+S), "send text" (to the device clipboard or typed independent of the keyboard layout) and "lock device".
- Remote desktop: header shows resolution, codec, frames per second, bandwidth and session duration.
- Availability: hover tooltips. Day bars show date, percentage, online time and downtime, timeline segments show status, from–to and duration.

### Fixed
- Remote desktop: after Ctrl+Alt+Del "screen not available: access denied" stayed on screen. The helper now reopens the input desktop after an error and the message disappears once frames arrive again.
- Remote desktop: in a maximized window the picture was not fitted to the height and got cut off at the bottom.

### Still open
- Video encoding (H.264), virtual display, file upload via drag and drop, screen capture on Linux and macOS.

## [0.7.0] - 2026-12-21

### Added
- User management: any number of users with their own password, display name and email. Users can be disabled and passwords reset (optionally forcing a change at next sign-in).
- Groups: collect users in groups and grant permissions to groups or directly to users. Starter groups "Administratoren", "Techniker" and "Nur lesen".
- Fine-grained permissions per function: view, edit and remove devices, uninstall agent, view screen, control device, view, edit, create and delete customers, install agent, renew tokens, view and manage users, view audit log, plus full access. Most permissions can be restricted to single customers. Menus, buttons and lists only show what the user may do.
- View-only remote desktop: without "control device" the server filters out mouse, keyboard and Ctrl+Alt+Del.
- Two-factor sign-in with an authenticator app (TOTP), passkeys (WebAuthn) or both, plus recovery codes. 2FA can be made mandatory per user.
- "Mein Konto" (my account) page: profile, change password, set up 2FA.
- Audit log: sign-ins, failed attempts and changes to users, permissions, devices, customers and sites, with filters (12 months).
- Lockout protection: the last active user with full access cannot be deleted, disabled or stripped of rights. Emergency reset via `BASTION_ADMIN_RECOVER=true`.
- Accounts are locked for 15 minutes after 5 failed attempts.
- Remote desktop opens in its own window without tabs and menu.

### Changed
- The previous admin account from `BASTION_ADMIN_USER` / `BASTION_ADMIN_PASSWORD` is migrated automatically on first start as a user with full access. After that user management applies and the password in `.env` is no longer needed.
- The web UI uses the full screen width.
- The sign-in rate limit only counts form submissions, not page views.

## [0.6.1] - 2026-12-21

### Added
- Clicking a daily availability bar opens the day view: availability and online time of that day, a timeline from 00:00 to 24:00 and the outages on that day. The arrow buttons or arrow keys switch to the previous or next day.

## [0.6.0] - 2026-12-21

### Added
- New device page: header with device icon, status, device type, customer and site, operating system and last signed-in user. On the right "Fernwartung" and a "…" menu (which now holds "Gerät entfernen").
- Tabs "Übersicht" (overview) and "Hardware".
- Availability: daily bars for 30 days, a timeline of the last 24 hours, an overall value and the latest outages of 5 minutes or more. It is based on the new connection history the server records from this version on (90 days).
- General information: device type, OS version and build, boot time, time zone, manufacturer, model, serial number and domain or workgroup.
- Tiles for agent status, site (changeable in place), tags, notes and storage (usage per drive).
- For this the agent also reports manufacturer, model, serial number, signed-in user, boot time and drives (Windows via WMI).

## [0.5.0] - 2026-12-21

### Added
- Remove devices: the device page has "Gerät entfernen". A dialog explains what happens; to confirm you type "entfernen".
- Optionally the agent uninstalls itself completely (service, program, configuration and credentials) on Windows, Linux and macOS.
- Offline devices are marked as "Wird entfernt" and uninstall on their next check-in. If a device stays silent for 7 days, only the entry is deleted. The period can be changed with `Bastion__RemovalGracePeriod`. A pending removal can be cancelled.

### Changed
- After a connection loss the agent reconnects through its own loop and notices right away when the server no longer knows it. If a device is removed without uninstalling, an agent that keeps running registers again as a new device.

## [0.4.1] - 2026-12-21

### Fixed
- Docker image: without `--build-arg VERSION=…`, server and agents were wrongly built as version 0.1.0. Without a build argument the version now comes from `Directory.Build.props`. Agents installed as 0.1.0 already contain the auto-update and update themselves to 0.4.1 with this image.

## [0.4.0] - 2026-12-21

### Added
- Remote desktop in the browser (Windows for now): "Fernwartung" on the device page starts a session with screen, mouse and keyboard. Everything runs over the same HTTPS port as the web interface; the server only relays the data. No MeshCentral, no extra port.
- Remote desktop shows all monitors including the mouse pointer and also works on the sign-in, lock and UAC screens. Button for Ctrl+Alt+Del, quality levels, fit to window and full screen.
- Only changed screen areas are sent as JPEG. The agent waits for acknowledgements from the browser so nothing piles up on slow links.
- Automatic agent updates: agents update themselves to the server's version. Updates are signed with an Ed25519 key of the server that every agent pins on first connect. The agent also checks the checksum and runs the new version once as a test before installing it.
- The device page shows when an agent update is pending.
- New setting `BASTION_AGENT_AUTO_UPDATE` (default `true`) to turn auto-updates off.

### Changed
- For Ctrl+Alt+Del the agent sets the Windows policy `SoftwareSASGeneration` to "services" if needed.
- Agent packages are somewhat larger because of the image encoder (SkiaSharp).

### Note
- All agents have to be brought to 0.4.0 manually once (run the install command again, the registration is kept). After that, new versions arrive automatically.

## [0.3.0] - 2026-12-21

### Added
- Customers and sites: new page "Kunden & Standorte" to create, edit and delete customers and their sites (with address and notes).
- Every site has its own enrollment token. On "Agent installieren" you can pick a site; the commands then carry its token and new devices show up at that site right away. The token can be renewed on the site page.
- Device page with all details and a site selector. Devices can be moved to another site at any time.
- Device list with a "customer / site" column and a filter by customer, site or "unassigned".

### Changed
- Customers, sites and devices are linked internally by ID only. Names can change without breaking any assignment.
- `BASTION_ENROLLMENT_TOKEN` is now optional. Devices registered without a site show up as "unassigned".
- Customers that still have sites and sites that still have devices cannot be deleted by accident.

## [0.2.0] - 2026-12-21

### Added
- New web interface design: sidebar navigation, top bar, key figures (total, online and offline devices) and the device list as a card. The look is inspired by OpenRMM but uses its own colours, its own logo and its own code.
- The installed server version is shown at the bottom left of the sidebar and on the login page.
- Toggle between light and dark theme (dark is the default, the choice is stored in the browser).
- On narrow screens the sidebar opens from a menu button.

## [0.1.1] - 2026-12-21

### Fixed
- Windows: The service description shows umlauts correctly again ("Agent für Bastion RMM" instead of "Agent fÃ¼r Bastion RMM"). Running the installer again also fixes devices that are already installed.

## [0.1.0] - 2026-12-21

### Added
- First release: server (ASP.NET Core, PostgreSQL) as a Docker image and agent for Windows, Linux and macOS (x64 and ARM64).
- Agents enroll with an enrollment token and appear in the device list with operating system, CPU, memory and online status.
- "Install agent" page with downloads of the agent packages and a ready-made install command for each platform.
- Runs behind a reverse proxy such as Caddy without its own certificate, or with a custom or self-signed certificate.
- Agents can pin the server certificate by its fingerprint.
- Versioned releases with agent packages and checksums, server image with a version tag.
