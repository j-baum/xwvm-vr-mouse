# XWVM VR Mouse

Disables VR controller pointers in XWVM and makes the normal mouse work in VR, along with a few VR quality-of-life tweaks:

- Mouse control across VR menus, clickable 3D cockpit switches, and the Film Room file picker (with VR recenter support).
- Applies XWVM's **Exterior HUD** setting to VR over-the-shoulder view.
- Highlights the targeting reticle centre dot in VR when weapon convergence is enabled.
- Stabilizes the VR target selection box so it stays aligned to your ship instead of rotating with your head.

## Install

This download includes the mouse plugin, BepInEx 6 and its Doorstop loader.

To install just copy the contents of the `plugin` folder beside `xwvm.exe`.

In case any of the files already exist, for instance because other BepInEx plugins are already installed, it is recommended to not overwrite those files. As long as the existing version of BepInEx is BepInEx 6 for Unity Mono the plugin will still work.

## Disable

Rename the file extension of `BepInEx/plugins/XwvmVrMouse/XwvmVrMouse.dll` to anything else.

## Building from source

This is a normal C# class-library project. The Unity Editor is not required.

You need:

- The .NET SDK or Visual Studio.
- A local copy of XWVM. The compiler uses DLLs from `xwvm_Data/Managed` as
  references; it does not modify them.

Build from the repository folder in Command Prompt:

```cmd
dotnet build source/plugin/XwvmVrMouse.csproj -c Release -p:XwvmDir="C:\Program Files (x86)\XWVM"
```

The compiled plugin will be written to:

```text
source/plugin/bin/Release/netstandard2.1/XwvmVrMouse.dll
```

Visual Studio can also open and build `XwvmVrMouse.csproj`, provided the
`XwvmDir` build property points to the XWVM folder.

## Creating the release ZIP

The release version is set by the `<Version>` value in
`source/plugin/XwvmVrMouse.csproj`. It is not incremented automatically. Before
building a new release, change that value; both the compiled plugin and the
packaging script read it from the project file.

After building successfully, run this from the repository folder in Command Prompt:

```cmd
tools\package-release.cmd
```

The script does not compile the plugin, so the build command above must succeed
first. It verifies that the built `XwvmVrMouse.dll` matches `<Version>` in
`XwvmVrMouse.csproj`, then:

1. Copies the newly built `XwvmVrMouse.dll` into the `plugin` installation layout.
2. Adds the README, third-party notices and licenses.
3. Creates the complete release ZIP at:

```text
dist/XWVM-VR-Mouse-<VERSION>.zip
```

## Publishing the GitHub release

After the ZIP has been tested, stage and commit the release changes, create the
tag, and push both `main` and the tag:

```cmd
git add -A
git commit
git tag v1.0.0
git push origin main v1.0.0
```

`git commit` (without `-m`) opens your editor so you can write multi-line
release notes—put a short summary on line 1, a blank line on line 2, and `- `
bullet points below:

```text
Release v1.0.0: short summary

- First change
- Second change
```

Pushing a tag whose name starts with `v` runs `.github\workflows\release.yml`.
The workflow verifies that the tag and bundled DLL match `<Version>` in
`source/plugin/XwvmVrMouse.csproj`, creates the ZIP from the tagged files, and
publishes the GitHub release using that commit's message as the release notes.



Third-party components and their source links are documented in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Released under the [MIT License](LICENSE).
