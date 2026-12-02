# XWVM VR Mouse

Disables the VR controller pointers in XWVM and makes the normal mouse cursor work in VR.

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
dotnet build source/plugin/XwvmVrMouse.csproj -c Release -p:XwvmDir="C:\path\to\XWVM"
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
building a new release, change that value. You must also type the same version
number in the packaging command; the script does not read it from the project.

After building successfully, run this from the repository folder in Command Prompt:

```cmd
tools\package-release.cmd 1.0.0
```

`1.0.0` is the version number used in the ZIP filename. The script does not
compile the plugin, so the build command above must succeed first. It then:

1. Copies the newly built `XwvmVrMouse.dll` into the `plugin` installation layout.
2. Adds the README, third-party notices and licenses.
3. Creates the complete release ZIP at:

```text
dist/XWVM-VR-Mouse-1.0.0.zip
```

## Publishing the GitHub release

After the ZIP has been tested, commit the release changes, create the tag and
push both `main` and the tag:

```cmd
git add .
git commit -m "Release v1.0.0"
git tag v1.0.0
git push origin main v1.0.0
```

Pushing a tag whose name starts with `v` runs the GitHub release workflow defined in `.github\workflows\release.yml`. The
workflow creates the ZIP from the tagged files and publishes it as a GitHub
release.



Third-party components and their source links are documented in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Released under the [MIT License](LICENSE).
