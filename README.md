# XWVM VR Mouse

Disables the VR controller pointers in XWVM and makes the normal mouse cursor work in VR.

## Install

This download includes the mouse plugin, BepInEx 6 and its Doorstop loader.

If the XWVM folder does not contain `version.dll` or a `BepInEx` folder, put the
contents of the download's `plugin` folder beside `xwvm.exe`.

If the XWVM folder already contains `BepInEx/core` and `BepInEx/plugins`, do not
overwrite its loader files. Copy only
`plugin/BepInEx/plugins/XwvmVrMouse/XwvmVrMouse.dll` into the corresponding
`BepInEx/plugins/XwvmVrMouse/` folder.

If `version.dll` exists without a `BepInEx` folder, do not overwrite it. It
belongs to another mod or loader and may conflict with Doorstop.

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
