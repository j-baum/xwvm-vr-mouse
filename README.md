# XWVM VR Mouse

Disables the VR controller pointers in XWVM and makes the normal mouse cursor work in VR.

## Install

Download the release ZIP and put the contents of its `plugin` folder beside `xwvm.exe`.

## Disable

Rename `BepInEx/plugins/XwvmVrMouse/XwvmVrMouse.dll` to `XwvmVrMouse.dll.disabled`.

## Build

The plugin builds against the DLLs in an existing XWVM installation:

```powershell
dotnet build source/plugin/XwvmVrMouse.csproj -c Release -p:XwvmDir="C:\path\to\XWVM"
```

`source/loader-readonly` contains the small transformation applied to the bundled
`BepInEx.Core.dll`. It prevents BepInEx from writing configuration files automatically.
The exact change and third-party source links are documented in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Released under the [MIT License](LICENSE).
