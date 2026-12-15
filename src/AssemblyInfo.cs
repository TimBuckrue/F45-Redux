// What RETUBED's Mods page shows for the DLL (it reads these without loading it): the name and version come from
// [BepInPlugin] in Plugin.cs, the description and author from here.
using System.Reflection;

[assembly: AssemblyTitle(F45Redux.Plugin.Name)]
[assembly: AssemblyProduct(F45Redux.Plugin.Name)]
[assembly: AssemblyDescription("H3VR's Friendly 45 Range and Spooky 45 Range as sandbox levels, and its Thing Flinger in the Vendo, converted from your own H3VR install.")]
[assembly: AssemblyCompany("TimBuckrue")]
[assembly: AssemblyVersion(F45Redux.Plugin.Version + ".0")]
[assembly: AssemblyInformationalVersion(F45Redux.Plugin.Version)]
