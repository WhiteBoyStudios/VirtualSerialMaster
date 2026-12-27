# Building it yourself

## The programs

You need 64-bit Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Visual Studio isn't
needed.

    git clone https://github.com/WhiteBoyStudios/VirtualSerialMaster
    cd VirtualSerialMaster
    powershell -ExecutionPolicy Bypass -File build\Publish.ps1

`out\VirtualSerialMaster` then holds the same files as a release: the app, the command line, the driver scripts and the
licences. Copy the folder wherever you like, and go on with [setting up the driver](driver-setup.md).

## Tests

    dotnet test tests/VirtualSerialMaster.Core.Tests
    dotnet test tests/VirtualSerialMaster.App.Tests

These need no radio, driver or Windows. `tests/VirtualSerialMaster.EndToEnd` goes through real COM ports, with separate
processes and a simulated radio. It needs one virtual-com port per client plus one for the radio, and refuses any other
kind, so it can't reach a real radio:

    dotnet run --project tests/VirtualSerialMaster.EndToEnd -- run COM50 COM40 2000 10

That is the radio's port, the first client's port, commands per client, and clients (1 to 10).

## The driver

You don't have to build the driver: the setup script downloads virtual-com's own release. To build it anyway, get version
1.0.3 of its source and follow [its build instructions](https://github.com/vcns/virtual-com#building), which need Visual
Studio's C++ Build Tools. Then give the result to the setup script:

    powershell -ExecutionPolicy Bypass -File driver\Install-Driver.ps1 -Package C:\src\virtual-com\out\Release\package

A driver you compiled still has to be signed, which is what the script does.

## Making a release

1. Change `Version` in `Directory.Build.props` and the status in `README.md`, and commit.
2. On GitHub, open **Actions**, choose **Build**, and choose **Run workflow** on `main`.
3. GitHub builds and tests it, and makes a draft release. Write its notes, then publish it.
