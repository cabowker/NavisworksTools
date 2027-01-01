# BIM Tools for Navisworks

A free, open-source add-in for **Navisworks Manage 2024–2027** that takes the repetitive work out of clash coordination. It adds a **BIM Tools** tab to the ribbon.

## Install

1. Download the `.msi` from the [latest release](https://github.com/cabowker/NavisworksTools/releases/latest).
2. Close Navisworks and run it. It installs for everyone on the PC, so it needs admin rights.

To remove it, use Windows **Settings › Apps**.

## Commands

| Button | What it does |
|---|---|
| **Clash Matrix** | Build and update clash tests from a trade-by-trade grid, using model files or selection sets. |
| **Group Clashes** | Group clashes by level, grid, distance, element, property and more, in any combination. Preview first, number the groups, save presets. Each test can remember its own rules. |
| **Clash N Group** | Run every clash test, then group the new clashes by each test's rules. Existing groups, comments and assignments stay as they are. |
| **Select N Group** | Box-select model items in the view and group their clashes. |
| **Renumber Groups** | Give groups made by hand, and single clashes, the same numbering and names. |
| **Export Clashes** | Export the elements in chosen clashes to XML, with their Revit IDs. |
| **Check for Updates** | Changes to **Update Available** when a new version is out. Click to see what's new and download it. |

Press **F1** on a button, or in any of the add-in's windows, to open its help. The help pages are in `NavisworksTools/Help` and work offline.

When Navisworks starts, the add-in asks GitHub for the number of the latest release. It sends nothing about you or your models.

## Build

You need Windows, the .NET 8 SDK or newer, and an IDE such as Rider or Visual Studio. You don't need Navisworks to compile: the API comes from the `Speckle.Navisworks.API` NuGet package.

1. Open `NavisworksTools.sln`.
2. Pick the configuration for your version, for example **Debug N27** for Navisworks 2027.
3. Build with Navisworks closed. The add-in is copied to `%AppData%\Autodesk\ApplicationPlugins`.

Remove the installed version first, or Navisworks loads the add-in twice.

If something goes wrong, look in `%LocalAppData%\NavisworksTools\debug.log`.

## Publish a release

For step-by-step instructions, including the one-time setup, see [How To Build and Sign the MSI](Installer/How%20To%20Build%20and%20Sign%20the%20MSI.txt).

1. Raise `AppVersion` in `Directory.Build.props`, then commit and push.
2. Run `az login`, then `Installer\build-installer.cmd`. For an unsigned build, skip the login and add `-p:Sign=false`.
3. [Create a release](https://github.com/cabowker/NavisworksTools/releases/new) with the tag `v` plus the version, for example `v1.0.2`. The update check reads this number.
4. Write what's new in the description, which is what users see in the update window.
5. Attach the `.msi` from `dist`, check that **Set as the latest release** is ticked, and publish.

Signing uses [Azure Trusted Signing](https://learn.microsoft.com/azure/trusted-signing/) and reads your account from `Installer\signing.json`, which isn't in the repository:

```json
{
  "Endpoint": "https://<region>.codesigning.azure.net/",
  "CodeSigningAccountName": "<account>",
  "CertificateProfileName": "<certificate profile>"
}
```

## License

[MIT](LICENSE). Navisworks is a trademark of Autodesk, Inc. This project isn't affiliated with or endorsed by Autodesk.
