# Genshin Wardrobe

A Windows desktop wardrobe for Genshin Impact. Import an outfit, preview it on the character, select an author's options and save or enable the look. This release targets the Windows game resource layout verified for **7.2.0**.

## Run the app

1. On this repository's **Releases** page, open the latest release. Under **Assets**, download **Genshin-Wardrobe-Windows-x64.exe**. It includes the .NET desktop runtime.
2. Open the downloaded EXE. Select the game installation folder containing `GenshinImpact.exe`.
3. Choose **Import outfit** and open an outfit ZIP. Choose the options in the fitting room, then add the outfit to your wardrobe. Close the game before enabling or disabling an outfit.

The interface and import reports open in English. Under **Language…**, choose **Load translation…** to use a language file or **Save English template…** to create one. A Ukrainian translation is available in the repository. [Ukrainian JSON](src/SkinSwitchNative/translations/uk.json) · [Translation instructions](src/SkinSwitchNative/translations/README.txt)

For a smaller download on computers with the **.NET 10 Desktop Runtime for Windows x64** already installed, extract **Genshin-Wardrobe-Windows-x64.zip** and run `SkinSwitchNative.exe` from the extracted folder.

## Build from source

Use Windows x64 with the .NET 10 SDK. Run these commands at the repository root in PowerShell.

```powershell
dotnet build src/SkinSwitchNative/SkinSwitchNative.csproj -c Release
dotnet run --project src/SkinSwitchNative/tests/WardrobeCheck.csproj -- --languages
dotnet run --project src/SkinSwitchNative/tests/WardrobeCheck.csproj -- --import-patterns
./Build-Release.ps1
```

The script creates the standalone EXE and the smaller ZIP in `release/`. On GitHub, open **Releases → Draft a new release**, choose a version tag and attach the EXE under **Attach binaries**. You can also attach the smaller ZIP. Click **Publish release** to make the downloads available.

The two checks above run without a game installation. To test a specific outfit and render its preview using an installed copy of the supported game, run the archive check:

```powershell
dotnet run --project src/SkinSwitchNative/tests/WardrobeCheck.csproj -- --audit-archives "C:\Games\Genshin Impact game" "C:\Outfits\Example.zip" preview
```

The archive check uses a temporary wardrobe and prints a JSON result for the selected outfit. See [third-party notices](THIRD_PARTY_NOTICES.md) for the resource library and catalog credits.
