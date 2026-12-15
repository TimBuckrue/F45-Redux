// What RETUBED's Mods page shows for the DLL (it reads these without loading it): the name and version come from
// [BepInPlugin] in Plugin.cs, the description and author from here.
using System.Reflection;

[assembly: AssemblyTitle(Friendly45Range.Plugin.Name)]
[assembly: AssemblyProduct(Friendly45Range.Plugin.Name)]
[assembly: AssemblyDescription("H3VR's Friendly 45 Range and Spooky 45 Range as sandbox levels, converted from your own H3VR install.")]
[assembly: AssemblyCompany("TimBuckrue")]
[assembly: AssemblyVersion(Friendly45Range.Plugin.Version + ".0")]
[assembly: AssemblyInformationalVersion(Friendly45Range.Plugin.Version)]
