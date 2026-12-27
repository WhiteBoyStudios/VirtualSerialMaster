# VirtualSerialMaster

Shares one physical serial device, such as a ham radio, between Windows programs. You choose how many virtual
COM ports each device gets, from 1 to 10, and each program opens its own. The splitter sends whole commands to the device one at a time, so commands never mix.

**Status: 0.2.2, for early testing.** The engine has shared a real Icom IC-7300MK2 between Ham Radio Deluxe and WSJT-X
for a few minutes with no errors or timeouts. Transmitting, other radios and long runs are untested. The desktop app is
new and has only been tested with a simulated radio. There is no installer yet.

## What it does

- **Arbitrated mode** sends one command, waits for its reply and gives it to the program that asked. Messages nobody
  asked for, such as dial changes, go to everyone.
- **Broadcast mode** gives every program everything the device sends, and still sends whole commands one at a time.
- **Command formats:** Icom CI-V, `;` (Kenwood, Yaesu, Elecraft), any other ending such as `\r\n`, or a pause in the data.
- **Port settings belong to the configuration.** A program that picks another baud rate changes nothing.
- **DTR and RTS are ignored by default**, so opening a program can't key a transmitter. One port can be the `Master`,
  or several can be `OrCombined`.
- **A stalled or killed program affects only itself.** Unfinished commands are thrown away.
- **An unplugged device is reopened by itself.** Commands sent while it was away are dropped, not sent later.

## Requirements

- Windows 10 version 1809 or later, or Windows 11, 64-bit x64
- The [virtual-com](https://github.com/vcns/virtual-com) driver, version 1.0.3. Its releases are signed with a test
  certificate for now, so Windows must be told to trust one. Read its documentation before doing that.

## Use

Start `VirtualSerialMaster.exe`, choose **Add a radio**, pick the radio's port and how many virtual ports you want, from
1 to 10. Windows asks for administrator permission if a port has to be added. Then set each program to its own virtual
port. Nothing else may use the radio's own port, including another splitter such as VSPE.

- The CI-V address in your programs must match the radio's.
- **Port open** means no radio has answered yet, **Connected** means it has, and **No answer** means commands go
  unanswered. Check the port, baud rate and address then.
- Set PTT to CAT. The programs' DTR and RTS are ignored unless you change that.
- Closing the window leaves sharing on, with an icon in the notification area. Use **Exit and stop sharing** there to stop.
- Only the ports you choose stay. Lowering the number or removing a radio removes its extra ports, and **Remove unused
  ports** appears if others are left over from an earlier setup.
- Your radios are saved in `%AppData%\VirtualSerialMaster`.

### Command line

`vsm.exe` does the same without a window. Don't run both for the same radio.

    vsm add config.json IC-7300MK2 COM7 115200 COM20 3      Share COM7 as 3 ports: COM20 to COM22
    vsm install-driver vcnsvcom.inf     Administrator, once
    vsm create-ports config.json        Administrator, once
    vsm run config.json                 Add --monitor to see all traffic

The last number of `add` is how many virtual ports to make, from 1 to 10. `vsm remove-ports config.json` removes them.

### Settings worth knowing

| Setting | Default | Meaning |
| --- | --- | --- |
| `mode` | `Arbitrated` | Or `Broadcast` |
| `framing.type` | `CiV` | Or `Delimiter` (with `delimiters`), or `QuietGap` (with `quietGapMs`) |
| `replyTimeoutMs` | 300 | Wait for a reply before the next command goes out |
| `repliesToAll` | false | Give replies to every program, not only the one that asked |
| `clients[].lines` | `Ignore` | Or `Master`, or `OrCombined` |
| `clients[].echo` | false | Repeat commands back, for programs that expect CI-V echo |
| `suppressEcho` | CI-V only | Hide the device's own echo |

### If the radio doesn't answer

Some USB devices may not reply until the PC turns DTR on. The splitter keeps DTR and RTS off, because radios can be set
to transmit from them. If nothing in the radio's menu uses DTR (on Icom: USB SEND and USB Keying), add
`"idleDtr": true` to the `device` section.

### Known limits

- With `;` commands, many radios don't answer a "set" command. The splitter can't tell in advance, so it waits for
  `replyTimeoutMs` each time. CI-V radios always answer, so they aren't affected.
- If a CI-V reply arrives after its timeout while another program's command is waiting, a bare OK can be credited to
  the wrong program. Raise `replyTimeoutMs` if the timeout counter grows.

## Build and test

Needs the .NET 10 SDK.

    dotnet build
    dotnet test tests/VirtualSerialMaster.Core.Tests
    dotnet test tests/VirtualSerialMaster.App.Tests

`tests/VirtualSerialMaster.EndToEnd` tests through real COM ports with separate processes and a simulated radio.
It needs one virtual-com port per client plus one for the radio, and refuses any other kind, so it can't reach a real radio:

    vsm-e2e run COM50 COM40 2000 10     Radio port, first client port, commands per client, clients (1 to 10)

## Licence

[Artistic License 2.0](LICENSE), except `third_party/virtual-com`, which is under the Microsoft Public License.
The app also uses the packages in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
