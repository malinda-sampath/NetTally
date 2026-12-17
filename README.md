# NetTally

A small Windows tray app that shows how much network data each app uses: live, today, per month, and per day.

- **Live:** a scrolling speed meter (last 60 seconds) plus download and upload speed per app, refreshed every second.
- **Today / Month:** total bytes per app.
- **By day:** daily totals for any month.
- **Data cap:** set a monthly limit and get a tray alert at 80% and 100% of it.
- Starts at logon, sits in the tray, about 20–30 MB of RAM and almost no CPU.
- No dependencies. It builds with the C# compiler that ships with Windows, so you don't need an SDK or an internet connection.
- Runs loaded inside PowerShell rather than as its own `.exe`, to get past Smart App Control on Windows 11 — see "How it runs" below before you install it.

## Install

1. Download or clone this repo.
2. Double-click **`install.cmd`** and accept the administrator prompt.

The installer:

1. Builds `bin\NetTally.dll`.
2. Copies it and `run.ps1` to `C:\Program Files\NetTally`.
3. Adds a Task Scheduler task named `NetTally` that runs `run.ps1` at logon, hidden, with highest privileges, so there is no UAC prompt at each boot.
4. Starts the app.

Click the tray icon to open the window. Right-click it for **Start with Windows**, **Open data folder** and **Exit**. Closing the window keeps NetTally running in the tray.

To update, pull the latest code and run `install.cmd` again.

## Uninstall

Run `uninstall.cmd`. Your usage history is kept. To delete it too, run `uninstall.cmd -RemoveData`.

## Build only

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1   # output: bin\NetTally.dll
powershell -ExecutionPolicy Bypass -File run.ps1      # run it (needs admin; see below)
```

Running `run.ps1` without administrator rights starts and then immediately shows an error, because Windows only lets administrators read network events. `install.cmd` and the scheduled task both run it elevated.

## How it runs (and why there's no NetTally.exe)

NetTally has no `.exe`. **Smart App Control**, a Windows 11 feature, blocks any unsigned, unrecognized binary outright — it has no per-app allow list and doesn't accept a self-signed certificate, so a plain compiled `.exe` just gets blocked with "An Application Control policy has blocked this file."

Instead, `run.ps1` reads `NetTally.dll` into a byte array and loads it with `[Reflection.Assembly]::Load(bytes)`, then calls `NetTally.Program.Run(args)` directly, all inside `powershell.exe`, which is signed by Microsoft. Loading the *same* file from disk (`LoadFile`) is still blocked; only loading it from memory is not — that's the entire trick, and it's why `run.ps1`, not .NET, opens the file.

Practically, this means:

- In Task Manager, NetTally shows up as **Windows PowerShell**, not `NetTally.exe`.
- Memory use is roughly 60–80 MB instead of 20–30 MB, because PowerShell itself is loaded.
- The scheduled task runs `conhost.exe --headless powershell.exe ... -File run.ps1`, which is how it starts with no visible window.
- `StartupTask.cs` can't use `Assembly.Location` (it's empty for a memory-loaded assembly), so `run.ps1` sets `NETTALLY_ROOT` to its own folder before loading the DLL, and `StartupTask.cs` reads that to build the scheduled task.

**Be aware of the trade-off:** this deliberately works around a security control, for this one app, on this one machine. It is not a general bypass technique, isn't meant to be reused elsewhere, and could stop working if Microsoft changes how Smart App Control treats in-memory assembly loads. If you'd rather not do this, the alternatives are to sign `NetTally.exe` with a real code-signing certificate (e.g. Azure Trusted Signing) or to turn Smart App Control off for the whole machine — see the project history/commit messages for that discussion.

## How it works

NetTally starts a real-time ETW session on the built-in `Microsoft-Windows-Kernel-Network` provider. The provider reports every TCP and UDP send and receive, with the process id and byte count. NetTally:

- maps each process id to its executable name, for example `chrome.exe`;
- adds the bytes to a per-app counter;
- once a second, turns the counters into live speeds and adds them to the day's totals;
- saves to disk every 60 seconds, on exit and when Windows signs out.

Data is stored as one tab-separated file per month in `%LOCALAPPDATA%\NetTally\usage-YYYY-MM.tsv`, with the columns `day`, `app`, `downBytes` and `upBytes`. You can open these files in Excel.

## Data cap

Set a monthly limit so a metered connection does not catch you out. Right-click the tray icon → **Set data cap…**, or click the usage strip at the top of the window, and enter a figure in GB (0 = no cap).

- The window shows a **This month: X of Y GB (Z%)** strip with a bar that turns amber past 80% and red once you are over.
- A tray alert pops up the first time this month's usage crosses **80%** and again at **100%**. Each fires once per month, even across restarts.
- The cap measures the same traffic the app counts (internet by default; LAN only if **Count LAN traffic** is on).
- Changing the cap re-arms the alerts, so a new, lower cap is re-checked against this month's usage straight away.

## VPN

With a VPN connected, your computer sends the same data twice over NetTally's view: once as each app's traffic, and again as the **encrypted tunnel** carrying it to the VPN server. Counting both would double your numbers.

NetTally folds the tunnel's own traffic into a single **VPN tunnel** row and keeps it out of the "apps" total and the data cap, showing it separately so nothing is hidden. The summary reads like `Today ↓ … ↑ … Total …  • VPN tunnel …`.

It recognises the tunnel by process name. The defaults cover OpenVPN and WireGuard (`openvpn.exe`, `openvpnconnect.exe`, `openvpnserv.exe`, `openvpnserv2.exe`, `wireguard.exe`, `wg.exe`). To change the list, edit `vpnProcesses=` in `%LOCALAPPDATA%\NetTally\settings.ini` (comma-separated) and restart; an empty value turns the folding off.

**Limitation — be aware:** this works only when your VPN carries the tunnel in its *own* process. Some setups (OpenVPN's DCO kernel mode) carry it inside Windows itself, so the tunnel traffic shows up under **`System`**, mixed with unrelated system traffic — NetTally can't split that out without wrongly dropping all of `System`, so it leaves it, and that traffic is double-counted. To check where yours lands: connect the VPN, open **Live**, download something, and see which row grows. If it's a dedicated VPN process not in the list, add it; if it's `System`, there's nothing safe to exclude.

## What is counted

| Traffic | Counted |
|---|---|
| Internet, where one side of the connection has a public address | Yes |
| Localhost (`127.x`, `::1`), such as local databases and dev servers | Never |
| LAN, where both sides are private, link-local or multicast | Only if **Count LAN traffic** is ticked (off by default) |
| The VPN tunnel carrier (when its process is recognised) | Shown as its own **VPN tunnel** row, kept out of totals (see above) |

Things to know:

- NetTally counts **payload bytes**. It doesn't count packet headers, so the totals are a few percent below what your ISP or router reports.
- App traffic sent through a VPN to private company addresses (`10.x`, `172.16–31.x`, `192.168.x`) counts as LAN.
- Windows services run inside `svchost.exe`. NetTally names each one by the services it hosts, for example `svchost: Delivery Optimization` or `svchost: Windows Update`. A few small services share one process and show as `svchost: A, B +2`. A plain `svchost.exe` row hosts no running service; the real one always hosts services, so that row is worth checking.
- History recorded before this change stays under a single `svchost.exe` row.
- Changing **Count LAN traffic** affects new traffic only. It doesn't recalculate existing history.
- Data from before NetTally was installed isn't available.

## Requirements

- Windows 10 or 11, 64-bit (ARM64 also works, through x64 emulation).
- .NET Framework 4.x, which is built into Windows.
- An administrator account, needed once for the installer.

## Project layout

```
src/
  Program.cs             library entry point (Run(args)), single instance, command-line switches
  DpiAwareness.cs        sets per-monitor DPI awareness in code (no .exe manifest to do it)
  EtwNetworkMonitor.cs   real-time ETW session (P/Invoke, no libraries)
  ProcessNames.cs        process id → exe name, with a 30 s cache
  ServiceHosts.cs        names svchost.exe by the Windows services it hosts
  UsageTracker.cs        thread-safe pending counters, live rates, formatting
  UsageStore.cs          monthly TSV storage and settings
  TrayApp.cs             tray icon, 1-second loop, saving
  MainForm.cs            the window
  StartupTask.cs         Task Scheduler registration
  AppIcon.cs             draws the tray icon at runtime
  Theme.cs               dark colour palette + dark title bar
  SpeedGraph.cs          live download/upload speed meter (Live view)
  CapDialog.cs           modal for entering the monthly data cap
run.ps1                  loads NetTally.dll into memory and runs it (see "How it runs" above)
build.ps1 / install.* / uninstall.*
```
