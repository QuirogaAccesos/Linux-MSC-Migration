# Testing the migration work

How to run and check the Parso side from Windows PowerShell on the machine that has the hardware. Companion to `CLAUDE.md` (facts) and `MIGRATION_PLAN.md` (tasks). The checks here need the hardware, so the user runs them, and the results go into the decision log of the plan. What can be checked without hardware is built and run in the cloud environment instead (`CLAUDE.md`, Build, run, test).

## 1. What you need

- .NET 8 SDK (`dotnet --list-sdks` shows a line starting with `8.`), and `git`, on the machine with the Picob, printer or card reader. The first build needs internet for the NuGet restore.
- Two PowerShell windows: window 1 builds and runs Parso and stays open, window 2 sends requests.
- Optional: Python 3 (`py`) for `tools/parso_client.py`. The PowerShell helpers below do the same without it.

## 2. Get the code and set the local config

```powershell
cd C:\Users\TREA\Documents\GitHub\Linux-MSC-Migration
git fetch origin
git checkout <branch to test>
git pull origin <branch to test>
```

If `checkout` complains about local changes, run `git stash` first and `git stash pop` at the end.

Edit the source file, never the copy in `bin`, because every `dotnet build` and `dotnet run` overwrites that copy:

```powershell
notepad Parso-main\Parso\Parso\appsettings.json
```

The settings that matter, by test. The file is JSON, so a backslash in a path must be doubled (`C:\\Users\\...`) or written as `/`; an unescaped `\U` stops Parso from starting.

| Test | Settings (under `AppSettings`) |
|---|---|
| Any | `Picob:AutoSetTimeEnabled` `FALSE` (so no clock command is sent to the Picob), `TestingMode:*` `FALSE` unless you want a simulator |
| Simulators, no hardware | `TestingMode:EnablePicobTest` `TRUE` (`CustomProcessor` `FALSE` gives `A1Tester`) |
| Real Picob | `Picob:Windows` the Picob's COM port (Device Manager, Ports), `Picob:PersistentConnection` `TRUE`, `Picob:DtrEnable` and `Picob:RtsEnable` `FALSE` (asserting them resets the board) |
| Printing | `PrintingTemplatesAbsoluteLocation` `PrintingTemplates` (relative, resolved against the app folder), `Printing:PrinterName` empty for the default printer |
| Card payments | `CardReader:Windows` the reader's COM port, `CardReader:CardReaderType` `1`, `CardReader:IncludeRPlog` `TRUE`, `CardReader:SendRPCardInsertedNotification` `TRUE` |

Run Parso (window 1) and leave it open:

```powershell
cd Parso-main\Parso
dotnet run --project Parso
```

Wait for `Server started and listening on 0.0.0.0:1994`. The log is the newest `Parso-main\Parso\Parso\bin\Debug\net8.0\logs\log-*.txt`:

```powershell
Get-Content Parso-main\Parso\Parso\bin\Debug\net8.0\logs\log-*.txt -Tail 40
```

To run a hand-edited copy in `bin` instead, use `dotnet run --project Parso --no-build`.

## 3. Send requests (window 2)

Load the helpers once per window:

```powershell
cd C:\Users\TREA\Documents\GitHub\Linux-MSC-Migration
. .\tools\parso_client.ps1
```

`Send-Parso '<json>'` prints the first frame that comes back. `Send-ParsoPayment '<json>'` prints every frame with its time until the reply arrives, which a card payment needs because the `CARDINSERTED` broadcast comes first. Add `| Tee-Object -FilePath name.txt` to keep a copy, with a different name each time.

The Python client does the same (`py tools\parso_client.py '<json>'`, `--listen` to keep reading frames), but Windows PowerShell 5.1 strips the inner quotes of an argument, so the request has to be written `'{\"2\":\"C\"}'`.

Replies are one `Response` object: `Success`, `HTTPStatus`, `OperationResult`, `Message`, `DeviceResponse`. Judge a request by `OperationResult`, not by `Success`: Parso answers its own failures with `Success` true.

## 4. Picob

Simulators (`EnablePicobTest` `TRUE`, no Picob needed):

```powershell
Send-Parso '{"2":"STATUS"}'   # {"connected":true,"ageMs":100,"C":0}
Send-Parso '{"2":"C"}'        # flips the simulated presence: {"C":1}, then {"C":0}
Send-Parso '{"2":"A"}'        # {"A":1}; Parso keeps running
Send-Parso '{"2":"H"}'        # success without a device response; Parso keeps running
```

Real Picob (`PersistentConnection` `TRUE`):

1. Picob unplugged: `STATUS` and `C` reply 500 `ERROR: PICOB NOT CONNECTED`, and the log shows one open failure, not one every few seconds.
2. Plug it in with the COM port from the config: within about 10 seconds `STATUS` shows `"connected":true`, then `ageMs` and `C` after the first poll.
3. `C` and `STATUS` follow the loop detector: 1 with a vehicle, 0 without.
4. `A` opens the barrier and replies `{"A": 1}`. It moves the real barrier.
5. Unplug it: after about three failed polls `STATUS` is `NOT CONNECTED` again, and it reconnects when you plug it back in.
6. Do not send `H` on a real kiosk: it cuts power to everything, the PC included.

## 5. Printing

Template `A` is the test ticket. Templates `B` (entry ticket), `C` (exit receipt) and `D` (the receipt a card terminal composes, task I4: one variable `ReceiptText` with the lines already wrapped to 32 characters) have a QR marker, and the reserved variable `QR` is the text of the QR code. Send every variable of the template, empty if unused, or its `#Name#` text prints.

```powershell
Send-Parso '{"1":{"A":{"TO":"1500","ST":"1400","DES":"100","NOM":"Test"}}}'
Send-Parso '{"1":{"B":{"Header":"Line 1","TicketId":"12345","Date":"Oct 02, 2026 03:45 PM","Footer":"Scan the QR at exit","QR":"https://example.com/ticket/12345"}}}'
Send-Parso '{"1":{"C":{"Header":"Line 1","Title":"RECEIPT","ReceiptNumber":"Receipt #: 987","AuthNumber":"Auth Number: 55","Amounts":"Amount: $12.50","Date":"Date/Time: Oct 02, 2026 03:50 PM","Footer":"Support 1 (877) 697-2646","QR":"https://example.com/app"}}}'
Send-Parso '{"1":{"D":{"ReceiptText":"SALE\nTOTAL: $4.00\nPURSUANT TO CARDHOLDER AGREEMENT\nPeñuelas, Bayamón: áéíóú ÁÉÍÓÚ ü Ñ ¿¡"}}}'
```

Each reply should be `SUCCESS: PRINTING COMMAND SENT SUCCESSFULLY`. On the `D` receipt the 32-character line should fit one line of 58 mm paper, and the last line shows whether the printer renders accents, `ñ` and `¿¡`: on Linux Parso sends text as UTF-8 with no code page command, so a printer set to another code page prints two wrong symbols for each of them. Check that the QR sits between the date and the footer, that nothing is cut off, and that a phone reads the QR. Without `QR` in the request the ticket prints as before, with no QR. To try another printer, set `Printing:PrinterName` to a name from `Get-Printer | Select Name` and restart Parso.

## 6. Card payments

The amount is `amountInPennies`. Against the staging gateway any amount is approved, even with an expired card, except the special amounts: 5.00 (`500`) and 6.00 (`600`) are declined, and 48.03 to 48.06 (`4803` to `4806`) simulate host errors. Use a different `clientTransactionID` and file name each time.

```powershell
Send-ParsoPayment '{"3":{"amountInPennies":30,"clientTransactionID":"T-APPROVED","testEth":false}}' | Tee-Object -FilePath approved.txt
Send-ParsoPayment '{"3":{"amountInPennies":500,"clientTransactionID":"T-DECLINED","testEth":false}}' | Tee-Object -FilePath declined.txt
Send-ParsoPayment '{"3":{"amountInPennies":4803,"clientTransactionID":"T-HOSTDOWN","testEth":false}}' | Tee-Object -FilePath hostdown.txt
```

How to tell the replies apart (the full mapping is in `MIGRATION_PLAN.md`, section 3, `Card payment replies`):

- Approved: `OperationResult` true, `SUCCESS: TRANSACTION SUCCESSFUL AND COMPLETE`, `LastTransactionStatus` `Status outcome good`.
- Declined or host error: `OperationResult` false, `...BUT INCOMPLETE`, `Status outcome bad`, and the receipt XML `Error` (`-001` host decline or host unreachable, `-002` no internet at the terminal).
- Timeout: remove the card, start a payment and wait 30 seconds. It replies 500 `ERROR: TIMEOUT`.
- Cancel: remove the card, start a payment, and within 30 seconds send `Send-Parso '{"3":{"cancelPayment":1}}'` from a third window. The cancel replies `CANCELLATION REQUEST SENT` and the payment replies `CANCELLED: PAYMENT CANCELLED BY REQUEST`. A cancel sent after the card was detected can race with the payment and does not stop it.
- Reader port held by another program: `ExceptionEncountered` true with the exception text in `Log`.

Real cards are charged on a live gateway. Mask the cardholder name and the card number before pasting a reply anywhere, and never copy the terminal's gateway key out of its support info.

## 7. Pango against Parso

Pango (built with `msbuild`, see `CLAUDE.md`) talks to Parso when its `App.config` has `HardwareMode` `LinuxController`, with `LinuxControllerHost` and `LinuxControllerPort` pointing at Parso (the keys are in both `App.config` files). Today that covers opening the barrier, vehicle presence (`PicobStatusInterval`), and printing the entry ticket and the exit receipt. In Pango's log look for `Picob status from Linux Controller OK`, and for the conditions `LINUX CONTROLLER NOT AVAILABLE`, `PICOB NOT CONNECTED TO LINUX CONTROLLER` and `LINUX CONTROLLER COULD NOT OPEN THE BARRIER!!`. Start Parso with a connected Picob (section 4) first.

Entry ticket (Entry app, `HardwareMode` `LinuxController`, Parso set up for printing as in section 5): pull a ticket at the Entry screen. Pango sends template `B` itself, even with `PostPrintTicket` `true`, and Parso's log shows the `{"1":{"B":{...}}}` request. The ticket should show the `ticketEntry.dat` header, `Ticket ID`, `Date`, the QR and the footer, and a phone should read the QR as the ticket text. Pango's log shows `Ticket printed successfully`, or `PRINTER ERROR - Linux Controller could not print the ticket` when Parso did not print it (check Parso's log for the reason).

Exit receipt (Exit app, `HardwareMode` `LinuxController`): tap the receipt button on the payment screen, then after an approved payment (and `PrintReceiptTimeout` ms) Pango sends template `C`. The receipt should show the `ReceiptHeader*` lines, the title, `Receipt #` and `Auth Number`, the amount lines, the date, the QR of `TicketQrText` when `QrPrint` is `true`, and the `ReceiptFooter*` lines. The business logo is not printed in this mode. Pango's log shows `Invoice #<n> printed successfully.` or `PRINTER ERROR - Linux Controller could not print the invoice`. With `UseFakePos` `true` the payment is approved without a card, which is enough to test the receipt.

RestApi (IIS, its `Web.config` with `HardwareMode` `LinuxController`): `POST <RestApiUrl>PrintTicket?terminalId=<id>&transientId=<n>` prints template `B` through Parso and answers `Success` true, or false with `Linux Controller could not print the ticket`. `POST <RestApiUrl>PostHardReset?installationId=<id>&terminalId=<id>` closes the kiosk app (`CloseApp`) and two seconds later sends `H` through Parso. On a real kiosk that cuts power to everything, the PC included, so try it only with the Picob simulator (`EnablePicobTest` `TRUE`), where Parso answers success and nothing happens; the RestApi log then shows `HardReset -- Successfully Hard Reset through Linux Controller`.

Card payments (Exit only) go through Parso when the Exit `App.config` has `PaymentProcessor` `LinuxController`; this is independent of `HardwareMode`. Leave `UseFakePos` `false`, keep `PaymentServiceEnabled` `true`, and set up Parso for card payments as in section 6. The Exit screen should show the card prompt while the reader waits, switch to the card-inserted prompt when Parso broadcasts `CARDINSERTED`, and then the approved, denied or failed screen. Pango's log (logger `LinuxControllerPaymentManager`) shows `Payment response: <message> - LastTransactionStatus: <status>` for each reply. Expected results with the staging amounts from section 6: 0.30 approved; 5.00 and 48.03 denied (`Error Code: -001`); no card for 30 seconds failed with `Timeout reading card`. If Parso is not running, the payment fails with `NO RESPONSE FROM LINUX CONTROLLER` once `PaymentProcessor-LinuxController-MaxPurchaseTimeout` (120 s) has passed, or at once when the connection is refused, and Pango sends a cancel if no card was inserted. Since task I6 Pango then asks Parso for the result before it gives up (`Payment query <id>: <message>` in its log), and when nobody answers it posts nothing and asks again later (`PAYMENT OUTCOME UNKNOWN, ClientTransactionId <id> will be queried again`).

With a Verizon terminal behind Parso (`CardReaderType` 2, task I5) the Exit config is the same, plus `PaymentProcessor-LinuxController-MaxPurchaseTimeout` `840`: a Verizon sale can take up to the settle wait, two logons and `SaleMaxSeconds` (about 13 minutes) before Parso replies, and with the default 120 s Pango would give up on a sale the terminal is still charging. There is no card-inserted prompt (the terminal has its own screen), so the Exit screen stays on the card prompt until the reply. Pango's log shows `Verizon response: <message> - Status: <n>` for each reply (`Verizon-00#Successful` and 0 approved, `Verizon-ZY#<terminal message>` and 1 declined, `Verizon-ERR#<text>` and 2 failed). After an approved sale and the customer's tap (or at once with `AutoPrintReceipt` `true`) Pango prints the terminal's copies with template `D`, one job each: the customer copy (none for ATH Movil) and the merchant copy when Parso's `PrintMerchantCopy` is `TRUE`, each with the QR when `QrPrint` is `true`.

Lost replies (task I6). Parso keeps the reply of every payment by `clientTransactionID` in `CardReader:ResultsFile` (`payment-results.json` in Parso's folder unless set). Ask for one from window 2 with `Send-Parso '{"3":{"queryPayment":"<id>"}}'`: it answers the stored reply, waits if the payment still runs, and answers 404 `NOT FOUND` for an unknown id. Sending a finished payment again with the same id and amount replays its reply without charging. To check the recovery with a real terminal: start a payment from Exit, close the Exit app while the terminal waits for the card, pay on the terminal, and start Exit again. Within a minute Exit's log shows `Payment request processed` (restarted inside the 60 s retry window, the same id resent) or `Recovering payment ... ClientTransactionId: <id>` and `Recovered payment <id> - Approved: True` (later), then the barrier opens, the receipt prints and the cloud gets `OK`; the terminal shows one sale. If Parso itself is restarted during a sale, that payment's outcome is lost: Exit posts `KO` with `ERROR: PAYMENT INTERRUPTED - OUTCOME UNKNOWN` and sends the mail `PAYMENT OUTCOME UNKNOWN` (when `EmailRecipients` is set), and the terminal's batch says whether the card was charged.

## 8. When you are done

Press Ctrl+C in window 1, then restore the files you edited, so none of the local config gets committed:

```powershell
cd C:\Users\TREA\Documents\GitHub\Linux-MSC-Migration
git restore Parso-main/Parso/Parso/appsettings.json
git status
```

Add any other file you touched to the `git restore` line. Report the results so they go into the decision log of `MIGRATION_PLAN.md`.

## 9. Mono spike (task A3)

Goal: see how far the Entry app gets on the Linux kiosk image under Mono, before any work on phases F and G. It needs task F1 (`AttachConsole` only on Windows): without it Entry stops on its first line under Mono, before any window opens. Build from a `main` that has F1.

1. On Windows, build Debug as usual (`CLAUDE.md`, Build), pack the output with `tar -czf "$env:USERPROFILE\Desktop\entry-debug.tar.gz" -C AA.Pango.App\bin\Debug .` (not a Windows zip, which can store backslashes in paths), copy it to the Linux machine (AnyDesk file transfer worked) and unpack it with `mkdir -p ~/lg1/entry && tar -xzf ~/Downloads/entry-debug.tar.gz -C ~/lg1/entry`. It holds `AA.Pango.App.exe`, the DLLs, `AA.Pango.App.exe.config` and the `.dat` / `.xml` files the app loads by relative name. Running the Windows build answers the questions of the spike; building on Linux is step 6 and optional.

2. On Linux, install Mono, the drawing library and fonts (Debian / Ubuntu names; other distributions have the same packages under similar names):

   ```bash
   sudo apt install mono-complete libgdiplus ca-certificates-mono fonts-crosextra-carlito fonts-dejavu
   mono --version
   cat /etc/os-release
   ```

   Carlito has the same metrics as Calibri, which the forms use; `Microsoft Sans Serif` falls back to the default sans font. `ca-certificates-mono` lets Mono trust the HTTPS certificate of the Pango cloud.

3. Edit `~/lg1/entry/AA.Pango.App.exe.config` (the copy, never the repo file):

   - `connectionStrings`, `LiteDB`: `Filename=/home/<user>/lg1/data/entry.db;Connection=shared;` (the committed value is a Windows path). The database lives in `~/lg1/data`, outside the app folder, because reinstalling a build replaces the app folder; Exit uses `exit.db` there, and no two processes may open the same file (F5). Create the folder once with `mkdir -p ~/lg1/data`.
   - `log4net`, file appender: `<file value="logs/" />`. Builds from F3 on already have it; older builds had `logs\`, which Mono turns into a file name with a backslash.
   - Both with `sed`, from `~/lg1/entry`: `sed -i 's#Filename=[^;]*\.db#Filename='"$HOME"'/lg1/data/entry.db#' AA.Pango.App.exe.config` and `sed -i 's#<file value="logs\\" />#<file value="logs/" />#' AA.Pango.App.exe.config`.
   - Set `HardwareMode` to `LinuxController` and keep `ReaderSource` `Output`: in `Direct` mode Mono throws on `SerialPort.ReceivedBytesThreshold` and the app never finishes starting (A3). Set `CheckLoopDetector` to `false` unless Parso and a Picob are running, or the Entry buttons only show the vehicle-not-present panel. Entry has no `UseFakePos`; it only matters for Exit.

4. Run it from its folder, because it loads `styles.dat`, `en.dat`, `es.dat` and `languagesSupported.xml` by relative name:

   ```bash
   cd ~/lg1/entry
   mono --debug AA.Pango.App.exe 2>&1 | tee spike-run1.txt
   ```

   Close the app with Ctrl+C in the terminal if the window has no way out; if it is wedged (a dialog crashed), use `pkill -9 -f AA.Pango.App.exe` from another terminal. Move the previous log away (`mv logs/<date>.log logs/run1.log`) before a new run so each run has its own file. Stack traces may lack line numbers: Mono does not read the Windows PDB files of a Visual Studio Debug build.

5. What to report (send `spike-run1.txt`, the newest file in `~/lg1/entry/logs/`, and screenshots):

   - Mono version and distribution (step 2).
   - Did a window open, full screen, with the `V4_Ticket_PH` layout? If not, the first exception in the terminal or the log.
   - Buttons (`RoundedButton`): shape, colors, text; fonts and text that is cut off or overlaps; images.
   - Touch or mouse clicks on the buttons and the on-screen keyboards.
   - Wedge input: with the main screen in front, scan a QR, or type some text and press Enter. Pango's log should show `Got value from output: <text>` and then `***** processQRCode *****`.
   - LiteDB: `pangodb.db` appears at the configured path and the log has no LiteDB errors.
   - Logs: `logs/` exists and gets a `dd.MM.yyyy.log` file.
   - Anything else that throws, with the exception text.

   Optional second run with `HardwareMode` `LinuxController` and Parso running on the same machine (sections 2 and 4, Linux port keys): this is the target setup, it uses no serial port in Pango, and Pango's log should show `Picob status from Linux Controller OK`. Pulling a ticket in `Direct` mode posts to the RestApi (`PostPrintTicket` `true`), which does not exist on Linux, so test printing only in `LinuxController` mode.

6. Optional, building on Linux. It needs `msbuild`, which comes with the `mono-complete` package from the Mono project's own repository (not always with the distribution's package). From the repo root, after `git clone` or `git pull` on the Linux machine:

   ```bash
   cd PangoAppQR-develop
   msbuild AA.Pango.App/AA.Pango.App.csproj -t:Restore -p:RestorePackagesConfig=true
   msbuild AA.Pango.App/AA.Pango.App.csproj /p:Configuration=Debug
   ```

   Build only the Entry project: the RestApi needs IIS build targets and the Exit project needs the AMP DLL path. Report the errors if it fails; this has not been tried.

The results go into the decision log of `MIGRATION_PLAN.md`. The first run (2026-11-09) is recorded there; known problem until F4 is done: the window stays at 1600x900. Judge the speed of the on-screen keyboards on site, not through AnyDesk, which delays every screen update by about a second (F7). After F6 the plate dialog should close cleanly when its 10 s keyboard timeout runs out (press the plate/phone button and wait without typing: the app must return to the main screen and keep working).

## 10. Exit app under Mono

Same machine and Mono packages as section 9. Exit has not run under Mono before. Run it in its own folder with its own LiteDB file, and never at the same time as Entry (both are `AA.Pango.App.exe`).

1. On Windows, from `PangoAppQR-develop` (PowerShell with the `msbuild` alias, `CLAUDE.md`), build AMP first, then Exit, and pack the Exit output:

   ```powershell
   msbuild AA.PangoApp.Payments.AMP\AA.PangoApp.Payments.AMP.csproj /p:Configuration=Debug /v:m; msbuild AA.Pango.App.Exit\AA.Pango.App.Exit.csproj /p:Configuration=Debug /v:m; tar -czf "$env:USERPROFILE\Desktop\exit-debug.tar.gz" -C AA.Pango.App.Exit\bin\Debug .
   ```

2. Copy `exit-debug.tar.gz` to Debian (AnyDesk) and set up the copied config, from a terminal there:

   ```bash
   mkdir -p ~/lg1/exit ~/lg1/data && tar -xzf ~/Downloads/exit-debug.tar.gz -C ~/lg1/exit && cd ~/lg1/exit
   sed -i 's#Filename=[^;]*\.db#Filename='"$HOME"'/lg1/data/exit.db#' AA.Pango.App.exe.config
   sed -i 's#key="HardwareMode" value="Direct"#key="HardwareMode" value="LinuxController"#' AA.Pango.App.exe.config
   sed -i 's#key="UseFakePos" value="false"#key="UseFakePos" value="true"#' AA.Pango.App.exe.config
   sed -i 's#key="PaymentProcessor" value="AMP"#key="PaymentProcessor" value="LinuxController"#' AA.Pango.App.exe.config
   grep -n 'exit.db\|"HardwareMode"\|"UseFakePos"\|"PaymentProcessor"\|<file value' AA.Pango.App.exe.config
   ```

   The `grep` must show the Linux LiteDB path, `LinuxController` twice, `UseFakePos` `true` and `<file value="logs/" />`. `UseFakePos` approves every payment without a card reader; `PaymentProcessor=LinuxController` keeps the AMP driver (a COM port) from loading.

3. Run it like Entry, with the X input method off: `cd ~/lg1/exit && MONO_WINFORMS_XIM_STYLE=disabled mono --debug AA.Pango.App.exe 2>&1 | tee exit-run1.txt`. Without the variable Exit aborted in libX11 after a few presses of the start button (decision log, 2026-11-16) (`pkill -9 -f AA.Pango.App.exe` from another terminal if it wedges). Judge timing on site, not through AnyDesk.

4. What to try and report (`exit-run1.txt`, the newest file in `~/lg1/exit/logs/`, screenshots):

   - The `V4_1opt` main screen: layout, images, buttons.
   - Each button and keyboard the main screen offers, including BACK and letting each screen time out without touching it. After every screen closes, the main screen must still react.
   - A plate or ticket the cloud knows, if there is one: the amount screen (`FormV4ShowReceipt`), the fake payment (approved), and what follows. Receipt printing goes to the Linux Controller and fails without a printer; that failure should only be logged.
   - Wedge input: type a ticket code and press Enter with the main screen in front (Pango's log: `Got value from output:`).
   - Anything that throws, or a screen that stays up and stops reacting. A dialog that closes itself while it has another dialog open on top is the case most likely to stick (section 9 and the F6 entry in `MIGRATION_PLAN.md`).

## 11. LiteDB with two processes (task F5)

Checks whether LiteDB's `Connection=shared` mode keeps two Mono processes from writing the same file at once. On Windows it does this with a named mutex. Needs Entry unpacked in `~/lg1/entry` (section 9) for its `LiteDB.dll`; the kiosk app does not have to run.

1. Copy `tools/litedb_shared_test.cs` (repo root) to Debian, or paste it there into a new file with a text editor, as `~/lg1/f5/litedb_shared_test.cs`.

2. Build it and copy `LiteDB.dll` next to it:

   ```bash
   cd ~/lg1/f5 && cp ~/lg1/entry/LiteDB.dll . && mcs -r:LiteDB.dll -out:f5.exe litedb_shared_test.cs
   ```

3. Mutex test, then two writers on one file, then the check:

   ```bash
   mono f5.exe mutex hold & sleep 1; mono f5.exe mutex try; wait
   rm -f test*.db; mono f5.exe write test.db A 2000 & mono f5.exe write test.db B 2000; wait; mono f5.exe check test.db
   ```

   Safe result: `mutex try: acquired=False -> shared between processes`, both writers with 0 errors, and `check` with 2000 documents for each writer and `total: 4000`. Anything else (`acquired=True`, errors, fewer documents, or `check FAILED`) means two Mono processes cannot share one LiteDB file. Run the second line two or three times; a race does not show up on every run.

4. Send the whole terminal output. The result goes into the F5 entry of the decision log and decides G2 (whether the RestApi can be a second process on the same LiteDB file).

## 12. Parso on the Linux kiosk (task H2)

The Linux kiosk (the Debian machine, swapped in on 2026-11-16) runs Parso with `deploy/parso/appsettings.json` from the repo root instead of the committed `appsettings.json`. That profile keeps the Picob port open with DTR and RTS off, sends no clock command, listens only on 127.0.0.1, prints to the CUPS queue `POS58`, and names the serial devices by USB port:

| Device | Linux name (by USB port) | Today |
|---|---|---|
| Picob (Silicon Labs CP2102N) | `/dev/serial/by-path/pci-0000:00:14.0-usb-0:4.2:1.0-port0` | `ttyUSB0` |
| Card reader (Prolific PL2303) | `/dev/serial/by-path/pci-0000:00:14.0-usb-0:4.3:1.0-port0` | `ttyUSB1` |

The `by-path` names stay the same across reboots and replugs as long as each cable stays in the same USB port. If a cable moves, run `ls -l /dev/serial/by-path/` and update the profile. The scanner (`/dev/ttyACM0`) is not used by Parso.

Parso lives in `~/Documents/TREA`, where a GNOME autostart entry (`~/.config/autostart`, named "Pango", `Exec=/home/TREA/Documents/TREA/TREA`, `Terminal=true`) starts it in a terminal window at login. Deploy into that folder so the autostart keeps working, until H3 replaces it with a service.

1. On Windows, from the repo root (GitHub Desktop on `main`), publish Parso for Linux and copy the profile and the client next to it:

   ```powershell
   dotnet publish Parso-main\Parso\Parso -c Release -r linux-x64 --self-contained false -o "$env:USERPROFILE\Desktop\parso-linux"; Copy-Item deploy\parso\appsettings.json, tools\parso_client.py "$env:USERPROFILE\Desktop\parso-linux\"; tar -czf "$env:USERPROFILE\Desktop\parso-linux.tar.gz" -C "$env:USERPROFILE\Desktop\parso-linux" .
   ```

   `-r linux-x64` makes the Linux program file `TREA` that the autostart runs; the Debian machine has the .NET 8 runtime, so the publish is framework-dependent. The copy of the profile replaces the committed `appsettings.json` in the output.

2. On Debian, stop the running Parso, keep the old folder and unpack the new one:

   ```bash
   pkill -x TREA; mv ~/Documents/TREA ~/Documents/TREA-old-$(date +%Y%m%d-%H%M)
   mkdir -p ~/Documents/TREA && tar -xzf ~/Downloads/parso-linux.tar.gz -C ~/Documents/TREA && cd ~/Documents/TREA && chmod +x TREA && ls -l System.IO.Ports.dll && grep -c SafeSerialDeviceHandle System.IO.Ports.dll
   grep -n '"ListenAddress"\|"PersistentConnection"\|"DtrEnable"\|"RtsEnable"\|"AutoSetTimeEnabled"\|"PrinterName"' appsettings.json
   ./TREA
   ```

   `ls` must show `System.IO.Ports.dll` at about 74 KB (74,512 bytes) and the first `grep` a number greater than 0: that is the Linux build, which a `-r linux-x64` publish puts in the root of the output (checked 2026-12-21; there is no `runtimes` folder then). The publish of 2026-11-17 had the 36 KB "not supported on this platform" build there instead, and every serial port failed with `Fail Open SerialPort` before the device was touched; if `ls` shows about 36 KB, publish again with `-r linux-x64` as in step 1. The second `grep` must show `127.0.0.1`, `TRUE` for `PersistentConnection`, `FALSE` for the other three, and `POS58`. Parso logs to the terminal and to `~/Documents/TREA/logs/`; wait for `Server started and listening on 127.0.0.1:1994`, and for `Picob port ... opened` (not `Cannot open Picob port`).

   To go back to the old Parso: `pkill -x TREA; rm -rf ~/Documents/TREA && mv ~/Documents/TREA-old-<date and time> ~/Documents/TREA`, then log out and in.

3. In a second terminal (`cd ~/Documents/TREA` first), the checks of sections 4, 5 and 6 with the Python client:

   ```bash
   python3 parso_client.py '{"2":"STATUS"}'
   python3 parso_client.py '{"2":"C"}'
   python3 parso_client.py '{"2":"A"}'
   python3 parso_client.py '{"1":{"A":{"TO":"1500","ST":"1400","DES":"100","NOM":"Test"}}}'
   python3 parso_client.py '{"1":{"B":{"Header":"Line 1","TicketId":"12345","Date":"Nov 16, 2026 03:45 PM","Footer":"Scan the QR at exit","QR":"https://example.com/ticket/12345"}}}'
   python3 parso_client.py '{"1":{"D":{"ReceiptText":"SALE\nTOTAL: $4.00\nPURSUANT TO CARDHOLDER AGREEMENT\nPeñuelas, Bayamón: áéíóú ÁÉÍÓÚ ü Ñ ¿¡"}}}'
   python3 parso_client.py --timeout 120 --listen 5 '{"3":{"amountInPennies":30,"clientTransactionID":"L-APPROVED-1","testEth":false}}'
   ```

   - `STATUS`: `"connected":true` within about 10 s of starting, then `ageMs` and `C`, and it stays that way. The first poll after Parso opens the port may fail once while the board starts (`Picob poll failed (1/3)`), and leftovers such as boot output are logged as `Picob data discarded before C`. `ERROR: PICOB NOT CONNECTED` with `Picob poll failed ... No hubo respuesta` on every poll means the port opened but the Picob does not answer `C`. Before B7 (2026-12-21) Parso missed the Picob's replies on Linux and showed exactly that; a `{"connected":true}` with no `C` that never gets one means a Parso from before B7 is running.
   - `C` follows the loop detector and `A` opens the barrier, as in section 4. Never send `H`: it cuts power to the whole kiosk.
   - Printing: `SUCCESS: PRINTING COMMAND SENT SUCCESSFULLY`, a test ticket, an entry ticket with its QR and a card receipt on the POS58. On the receipt, look at the last line: if the accents, `ñ` and `¿¡` come out as pairs of wrong symbols, the printer is not in UTF-8 (section 5).
   - Payment: the client waits only 10 s by default, so a payment needs `--timeout 120`. Without it the client gives up before the card is in, the payment still runs on the reader, and its result is lost (`Send message error: Cannot access a disposed object` in the log); a payment started while that one runs gets `BUSY`. Insert the card when the reader asks, wait for the reply before the next payment, and use a new `clientTransactionID` each time. `CARDINSERTED` arrives first, then the reply, as in section 6.

Printer queue. Parso prints with `lp -d POS58 -o raw`, and its `SUCCESS` reply only means CUPS accepted the job. On the kiosk the queue `POS58` (raw, from 2025) pointed at a printer that is no longer there (`usb://Gigadevice.../GD32 Printer`), so jobs waited in the queue forever. Check and fix it once per machine:

```bash
lpstat -v POS58; lpstat -o; sudo lpinfo -v | grep usb
cancel -a POS58
sudo lpadmin -p POS58 -v 'usb://0001A0000000/Printer%20in%20FS%20Mode?serial=0001A0000000' && sudo cupsenable POS58 && sudo cupsaccept POS58
printf 'Prueba CUPS POS58\n\n\n\n\n' | lp -d POS58 -o raw; sleep 3; lpstat -o
```

The `usb://` address is the one `lpinfo` lists for the printer that is plugged in (the POS58 shows up as `0471:0055`, "Printer in FS Mode"); `cancel -a` clears jobs that would otherwise print as soon as the queue works. The test prints a short strip and leaves `lpstat -o` empty. `printf ... | sudo tee /dev/usb/lp0` writes to the printer without CUPS, to tell a printer problem from a queue problem.

Send the terminal output of both windows and the newest file in `~/Documents/TREA/logs/`; results go into the decision log.

## 13. Pango on the Linux kiosk (task F4)

Entry on the kiosk, with Parso running as in section 12. One-time setup of the screen and fonts first.

1. Screen: 1600x900, the forms' design size, at which the screens fill the kiosk screen exactly as on Windows at 100% scaling. The screen does not list that mode, so the kiosk session (section 14) adds it with `xrandr --newmode` / `--addmode`. 1920x1080 also works after F4, but the keyboards' keys then stay left-aligned at their design size.

2. Fonts: the forms are scaled by the size of the default font, Microsoft Sans Serif, which Linux replaces with a wider one. Map it to Liberation Sans, which has the same size, by copying `deploy/pango/fonts.conf` (repo root) to `~/.config/fontconfig/fonts.conf`, then check:

   ```bash
   fc-match "Microsoft Sans Serif"
   ```

   It must print `Liberation Sans`. If it does not list Liberation at all, install it with `sudo apt install fonts-liberation2`.

3. On Windows, build Entry and pack it (`PangoAppQR-develop`, PowerShell with the `msbuild` alias):

   ```powershell
   msbuild AA.Pango.App\AA.Pango.App.csproj /p:Configuration=Debug /v:m; tar -czf "$env:USERPROFILE\Desktop\entry-debug.tar.gz" -C AA.Pango.App\bin\Debug .
   ```

4. On Debian, unpack, set the kiosk values and run:

   ```bash
   pkill -f AA.Pango.App.exe; mkdir -p ~/lg1/data; [ -f ~/lg1/entry/pangodb.db ] && [ ! -f ~/lg1/data/entry.db ] && mv -v ~/lg1/entry/pangodb.db ~/lg1/data/entry.db; rm -rf ~/lg1/entry && mkdir -p ~/lg1/entry && tar -xzf ~/Downloads/entry-debug.tar.gz -C ~/lg1/entry && cd ~/lg1/entry && rm -rf logs
   sed -i 's#Filename=[^;]*\.db#Filename='"$HOME"'/lg1/data/entry.db#; s#key="HardwareMode" value="[^"]*"#key="HardwareMode" value="LinuxController"#; s#key="ReaderSource" value="[^"]*"#key="ReaderSource" value="Output"#; s#key="CheckLoopDetector" value="[^"]*"#key="CheckLoopDetector" value="false"#; s#key="ShowAllButtons" value="[^"]*"#key="ShowAllButtons" value="true"#; s#key="PullTicketShowPhone" value="[^"]*"#key="PullTicketShowPhone" value="false"#; s#key="ShowTestInput" value="[^"]*"#key="ShowTestInput" value="false"#' AA.Pango.App.exe.config
   MONO_WINFORMS_XIM_STYLE=disabled mono --debug AA.Pango.App.exe 2>&1 | tee entry-kiosk.txt
   ```

   The first line moves a database left in the app folder by an older install to `~/lg1/data` before the folder is replaced. `CheckLoopDetector` `false` only while the Picob does not answer; `ShowAllButtons` and `PullTicketShowPhone` show the Pull Ticket button and print without asking for a phone.

5. Check: the main screen covers the whole screen from the top-left corner, with the header text not cut off; the plate keyboard shows all keys, Confirm, CLEAR and BACK; the phone keypad the same; Pull Ticket prints the entry ticket with its QR through Parso. Send screenshots (Print Screen, Screen) and `grep -n -E 'Linux Controller|LINUX CONTROLLER|Ticket printed|PRINTER|ERROR|FATAL' ~/lg1/entry/logs/*.log | tail -30`.

## 14. Kiosk sessions (trial)

Two login sessions, **LG1 Entry** and **N42 Exit**, that show only Parso and the app: no GNOME top bar, no desktop, the window at the top-left corner. They are separate choices on the login screen, so the GNOME desktop stays as it is. The files are in `deploy/kiosk/` (repo root): `start.sh` sets the screen to 1600x900 (adding that mode, which the screen does not list) on whichever output the screen is plugged into (the primary one, else the first connected; `xrandr` shows it as `HDMI-1`, `HDMI-2`, ...), turns the screen blanking off, starts the Openbox window manager, Parso from `~/Documents/TREA` and the app named by its argument: `entry` runs `~/lg1/entry` (sections 12 and 13), `exit` runs `~/lg1/exit` (section 15). `lg1-entry.desktop` and `n42-exit.desktop` call it with each. Closing the app ends the session. The login screen remembers the last session chosen, and the automatic login uses it. Starting it by itself at boot is part of H3.

1. One-time setup on Debian: install Openbox and put the three files in place (copy them from the repo with AnyDesk, or create them with a text editor). The last line removes the single **LG1 Kiosk** session of earlier versions:

   ```bash
   sudo apt install -y openbox
   mkdir -p ~/kiosk && cp ~/Downloads/start.sh ~/kiosk/start.sh && chmod +x ~/kiosk/start.sh
   sudo cp ~/Downloads/lg1-entry.desktop ~/Downloads/n42-exit.desktop /usr/share/xsessions/
   sudo rm -f /usr/share/xsessions/lg1-kiosk.desktop
   ```

2. Do it on site, not through AnyDesk (the remote view may drop when the session changes). Log out of GNOME (top-right menu, Power Off / Log Out, Log Out). On the login screen click the user, then the gear icon at the bottom right, choose **LG1 Entry** or **N42 Exit**, and enter the password.

3. Check, for LG1 Entry: the screen is 1600x900; Entry covers the whole screen from the top-left corner with no top bar; the plate keyboard, the phone keypad and the result panel open and close full screen; Pull Ticket prints (with the printer queue fixed, section 12); a scanned QR reaches the app. Entry's output goes to `~/lg1/entry/kiosk-session.txt` and its log to `~/lg1/entry/logs/`. Each session start adds a `screen <output>: <mode>` line to `kiosk-session.txt`, which must say `1600x900_60.00`; `xrandr` run later from GNOME shows GNOME's own resolution, not the kiosk session's. For N42 Exit the same, with Exit, its folder `~/lg1/exit` and the card checks of section 15.

4. To leave: Alt+F4 on the app ends the session and shows the login screen; pick **GNOME** with the gear icon to get the normal desktop back. If the screen hangs, press Ctrl+Alt+F3, log in on the text console and run `sudo systemctl restart gdm3`, which returns to the login screen.

## 15. Verizon terminal in the Exit app (task I7)

The kiosk drives the Verizon terminal from the Exit app itself, with the driver Evertec certified on Windows (`PaymentProcessor=Verizon`). The barrier and the printer go through Parso (`HardwareMode=LinuxController`), and the receipt the terminal composes prints on the POS58 through Parso (template `D`). Parso does not talk to the terminal. Only one program may log on to the terminal: never run the Windows Exit build against the same terminal at the same time.

1. Before the first sale:

   - Parso (section 12) must not drive the terminal. `grep -n CardReaderType ~/Documents/TREA/appsettings.json` must show `1`, not `2`.
   - Time zone: the batch closes at 23:59 local time. `timedatectl` must show the site's zone; if not, `sudo timedatectl set-timezone <zone>` (for example `America/Puerto_Rico`).
   - The terminal needs a fixed IP (a DHCP reservation on the router). Check that the kiosk reaches it: `timeout 3 bash -c '</dev/tcp/192.168.88.23/2030' && echo open` must print `open` (use the terminal's address if it is not `192.168.88.23`).

2. Build Exit on Windows and copy `exit-debug.tar.gz` to Debian as in section 10, step 1. Then on Debian (the first line keeps the LiteDB file and the Verizon files outside the app folder that a reinstall replaces):

   ```bash
   pkill -f AA.Pango.App.exe; mkdir -p ~/lg1/data; rm -rf ~/lg1/exit && mkdir -p ~/lg1/exit && tar -xzf ~/Downloads/exit-debug.tar.gz -C ~/lg1/exit && cd ~/lg1/exit && rm -rf logs
   sed -i 's#Filename=[^;]*\.db#Filename='"$HOME"'/lg1/data/exit.db#; s#key="HardwareMode" value="[^"]*"#key="HardwareMode" value="LinuxController"#; s#key="PaymentProcessor" value="[^"]*"#key="PaymentProcessor" value="Verizon"#; s#key="UseFakePos" value="[^"]*"#key="UseFakePos" value="false"#; s#key="PaymentProcessor-Verizon-ReferenceFile" value="[^"]*"#key="PaymentProcessor-Verizon-ReferenceFile" value="'"$HOME"'/lg1/data/verizon-reference.txt"#; s#key="PaymentProcessor-Verizon-SettleFile" value="[^"]*"#key="PaymentProcessor-Verizon-SettleFile" value="'"$HOME"'/lg1/data/verizon-last-settle.txt"#; s#key="ShowTestInput" value="[^"]*"#key="ShowTestInput" value="false"#; s#key="PrintReceiptTimeout" value="[^"]*"#key="PrintReceiptTimeout" value="5000"#' AA.Pango.App.exe.config
   grep -n 'exit.db\|"HardwareMode"\|"PaymentProcessor"\|"UseFakePos"\|PaymentProcessor-Verizon-\(Host\|TerminalId\|ReferenceFile\|SettleFile\|AutoSettle"\|PrintMerchantCopy\)\|"AutoPrintReceipt"\|"QrPrint"\|"ShowTestInput"\|"PrintReceiptTimeout"' AA.Pango.App.exe.config
   ```

   The `grep` must show the `~/lg1/data` paths, `LinuxController`, `Verizon`, `UseFakePos` `false`, the terminal's host and terminal id, `AutoSettle` `true`, `PrintMerchantCopy` and `AutoPrintReceipt` `false` (`true` only for a certification run), `ShowTestInput` `false` (the committed `true` shows the test input box over the title at the top left), and `PrintReceiptTimeout` `5000` (the time the approved screen gives the customer to tap the receipt button, which prints at the end of it; the committed 400 leaves no time to tap).

3. The API key: open the config with `nano ~/lg1/exit/AA.Pango.App.exe.config`, find `PaymentProcessor-Verizon-ApiKey` (Ctrl+W), type the key between the quotes of `value=""`, save with Ctrl+O and Enter, and leave with Ctrl+X. Type it on the kiosk only: never paste it in a chat, a ticket or the repo. It is lost with the next install, so step 3 is repeated after step 2.

4. Moving a kiosk that ran the Windows build: close the batch on the Windows build first (or let its 23:59 close run), or copy `verizon-reference.txt` and `verizon-last-settle.txt` from the Windows Exit folder into `~/lg1/data/`. Without the reference file the driver silently starts a new counter from the clock, and the terminal rejects a reference that is still in its open batch.

5. Start Parso (section 12), then Exit: `cd ~/lg1/exit && MONO_WINFORMS_XIM_STYLE=disabled mono --debug AA.Pango.App.exe 2>&1 | tee exit-verizon.txt`, or the **N42 Exit** kiosk session (section 14). Exit's log must show `Verizon/ECR automatic settle is on, scheduled for 23:59`.

6. Tests (task I8). Real cards are charged; refund them on the terminal. After each one, run `grep -h -E 'Verizon/ECR|Verizon-|provider receipt|PostChargePlateResult|PRINTER|ERROR|FATAL' ~/lg1/exit/logs/*.log | tail -30`:

   - Approved: `Verizon/ECR logon OK` (first sale only), the barrier opens, and after a tap on the receipt button the customer copy prints with the QR (`Provider receipt for invoice #<n> printed successfully.`). Put it next to a receipt from the Windows build: same lines, in the printer's font.
   - Declined (a card the terminal declines, or cancel on the terminal): the denied screen, nothing printed, and Exit starts the sale on the terminal again until 60 s (`PaymentRetryTimeout`) have passed since the customer's request.
   - ATH Movil: approved, and no customer copy (`The payment provider asked for no receipt on this transaction.`).
   - Terminal unplugged during a sale: after about 32 s (`PaymentProcessor-Verizon-StatusTimeout`) the failed screen with `Verizon-ERR#...`. Plug it back in; the next sale logs on again and works.
   - Batch close: leave Exit running over 23:59. The next morning the log shows `Verizon/ECR batch closed.` (or `had no open batch to close` after a day without sales) and `~/lg1/data/verizon-last-settle.txt` has today's date. If Exit was not running at 23:59, it closes the batch when it starts (`Verizon/ECR settle is due`).

   If Exit closes or crashes during a sale, the terminal may have charged the card without Exit knowing: check the terminal's last transaction before the customer pays again.
