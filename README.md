UnifiedTools — Revit Add-in

A custom Autodesk Revit add-in built in C# (.NET) designed to automate repetitive model setup, standardization, and cleanup tasks.

Features

View Management: Batch-creates, organizes, and renames views according to project naming conventions.

Grid Standardization: Adjusts grid bubble/symbol visibility and alignment, and renames grid lines consistently across views.

Model Cleanup: Detects and deletes duplicate elements to maintain a clean, lightweight, and coordinated BIM model.

Project Structure

UnifiedTools/
├── Commands/              # Revit ExternalCommand implementations
├── Resources/             # Ribbon icons and UI assets
├── App.cs                 # IExternalApplication entry point (Ribbon & Panel setup)
├── IconLoader.cs          # Helper class for loading embedded/resource icons
├── UnifiedTools.addin     # Revit add-in manifest file
└── UnifiedTools.csproj    # C# project configuration


Prerequisites

Autodesk Revit (compatible with your target Revit API version)

Visual Studio 2022 (or newer) with the .NET desktop development workload

.NET Framework / .NET matching your Revit version

Installation & Build

Clone the repository:

git clone https://github.com/<your-username>/UnifiedTools.git
cd UnifiedTools


Open the solution / project:
Open UnifiedTools.csproj in Visual Studio and verify that the RevitAPI.dll and RevitAPIUI.dll references match your local Revit installation path.

Build the project:
Build in Release or Debug mode. Output assemblies will be generated in bin/ (or Dist_/ if configured via post-build events).

Deploy to Revit:
Copy the compiled .dll files and UnifiedTools.addin into your Revit Addins folder (ensure the <Assembly> path inside UnifiedTools.addin points to UnifiedTools.dll):

%AppData%\Autodesk\Revit\Addins\<RevitVersion>\


Usage

Launch Autodesk Revit and open a project.

Navigate to the UnifiedTools tab in the Revit Ribbon.

Run the desired command to create/organize views, adjust and rename grids, or purge duplicate elements.

License

This project is licensed under the MIT License — see the LICENSE file for details.
