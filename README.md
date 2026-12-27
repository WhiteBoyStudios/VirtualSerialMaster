# VirtualSerialMaster

Shares one physical serial device, such as a ham radio, between up to ten Windows programs. Each program opens its
own virtual COM port. The splitter sends whole commands to the device one at a time, so commands never mix.

**Status: 0.1, engine and command line only.** The engine passes its tests against a simulated radio. It has not yet
been run through real Windows COM ports or with a real radio. There is no desktop app or installer yet.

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

    vsm example > config.json           An example with an IC-7300MK2 and an IC-7100. Edit the port numbers.
    vsm check config.json
    vsm install-driver vcnsvcom.inf     Administrator, once
    vsm create-ports config.json        Administrator, once
    vsm run config.json                 Add --monitor to see all traffic

`vsm remove-ports config.json` removes the virtual ports again.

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

### Known limits

- With `;` commands, many radios don't answer a "set" command. The splitter can't tell in advance, so it waits for
  `replyTimeoutMs` each time. CI-V radios always answer, so they aren't affected.
- If a CI-V reply arrives after its timeout while another program's command is waiting, a bare OK can be credited to
  the wrong program. Raise `replyTimeoutMs` if the timeout counter grows.

## Build and test

Needs the .NET 10 SDK.

    dotnet build
    dotnet test tests/VirtualSerialMaster.Core.Tests

`tests/VirtualSerialMaster.EndToEnd` tests through real COM ports with ten separate processes and a simulated radio.
It needs eleven virtual-com ports and refuses any other kind, so it can't reach a real radio:

    vsm-e2e run COM50 COM40 2000

## Licence

[Artistic License 2.0](LICENSE), except `third_party/virtual-com`, which is under the Microsoft Public License.
