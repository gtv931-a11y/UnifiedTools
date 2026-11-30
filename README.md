# UnifiedTools (Revit 2026)

An Autodesk Revit 2026 add-in built in C# (`.NET`) to automate repetitive view organization, grid standardization, and model cleanup workflows for BIM coordination.

## Key Features

* **View Management**: Creates, sorts, and renames views consistently according to project standards.
* **Grid Standardization**: Adjusts grid bubble/symbol visibility and alignment, and renames grid lines cleanly across views.
* **Model Cleanup**: Detects and deletes duplicate elements to keep large coordination models clean and manageable.

## Project Structure

```text
UnifiedTools/
├── Commands/          # Revit ExternalCommand implementations
├── Resources/         # Ribbon icons and UI assets
├── App.cs             # IExternalApplication entry point (Ribbon & Panel setup)
├── IconLoader.cs      # Helper class for loading icons
├── UnifiedTools.addin # Revit add-in manifest file
└── UnifiedTools.csproj# C# project configuration
