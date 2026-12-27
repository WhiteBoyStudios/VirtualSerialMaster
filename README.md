# VirtualSerialMaster

Shares one physical serial device, such as a ham radio, between Windows programs. You choose how many virtual
COM ports each device gets, from 1 to 10, and each program opens its own. The splitter sends whole commands to the device one at a time, so commands never mix.

**Status: 0.1.2, engine and command line only.** Version 0.1.1 passed its tests through real Windows COM ports with a
simulated radio. No real radio has answered through it yet. There is no desktop app or installer yet.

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

    vsm add config.json IC-7300MK2 COM7 115200 COM20 3      Share COM7 as 3 ports: COM20 to COM22
    vsm add config.json IC-7100 COM4 19200 COM30 2          Share COM4 as 2 ports: COM30 and COM31
    vsm check config.json
    vsm install-driver vcnsvcom.inf     Administrator, once
    vsm create-ports config.json        Administrator, once
    vsm run config.json                 Add --monitor to see all traffic

The last number is how many virtual ports to make, from 1 to 10. To change it later, run the same `add` command with
another number, then `create-ports` again. `vsm remove-ports config.json` removes the virtual ports.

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

`tests/VirtualSerialMaster.EndToEnd` tests through real COM ports with separate processes and a simulated radio.
It needs one virtual-com port per client plus one for the radio, and refuses any other kind, so it can't reach a real radio:

    vsm-e2e run COM50 COM40 2000 10     Radio port, first client port, commands per client, clients (1 to 10)

## Licence

[Artistic License 2.0](LICENSE), except `third_party/virtual-com`, which is under the Microsoft Public License.
