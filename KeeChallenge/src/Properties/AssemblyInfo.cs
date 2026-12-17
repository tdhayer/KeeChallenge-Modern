using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// General Information about an assembly is controlled through the following 
// set of attributes. Change these attribute values to modify the information
// associated with an assembly.
[assembly: AssemblyTitle("KeeChallenge")]
[assembly: AssemblyDescription("YubiKey challenge-response key provider for KeePass 2.x")]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyCompany("KeeChallenge-Modern Maintainers")]
// KeePass filters plugin assemblies using this exact product name.
[assembly: AssemblyProduct("KeePass Plugin")]
[assembly: AssemblyCopyright("Copyright (C) 2014-2026 Ben Rush; fork maintenance (C) 2022-2026 KeeChallenge-Modern Maintainers")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyCulture("")]

// Setting ComVisible to false makes the types in this assembly not visible 
// to COM components.  If you need to access a type in this assembly from 
// COM, set the ComVisible attribute to true on that type.
[assembly: ComVisible(false)]

// Resolve every P/Invoke (hid.dll, setupapi.dll, kernel32.dll) from System32 only, so a DLL
// planted beside KeePass.exe or in the working directory is never loaded.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

// Lets the regression suite drive the HID protocol with a simulated YubiKey.
[assembly: InternalsVisibleTo("KeeChallenge.RegressionTests")]

// The following GUID is for the ID of the typelib if this project is exposed to COM
[assembly: Guid("9916947a-d337-4720-b964-a33c8d53550b")]

// Version information for an assembly consists of the following four values:
//
//      Major Version
//      Minor Version 
//      Build Number
//      Revision
//
// You can specify all the values or you can default the Build and Revision Numbers 
// by using the '*' as shown below:
// [assembly: AssemblyVersion("1.0.*")]
// Pre-release: the file version stays below 3.0.0 so KeePass offers testers the final release.
// scripts/verify-release.ps1 enforces this.
[assembly: AssemblyVersion("3.0.0.0")]
[assembly: AssemblyFileVersion("2.99.0.1")]
[assembly: AssemblyInformationalVersion("3.0.0-beta.1")]
