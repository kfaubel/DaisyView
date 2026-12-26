# DaisyView Project Context

DaisyView is a .NET 8 WPF desktop image viewer using MVVM and a service-oriented codebase. The main shell is in `DaisyView/Views`, application coordination is in `DaisyView/ViewModels`, and filesystem/media/persistence behavior is in `DaisyView/Services`.

Refactoring work has introduced navigation, cache, snapshot, selection, random-order, Favorites, viewport, slideshow, and file-operation components in addition to the existing ViewModel and services. Run `dotnet test DaisyView.sln` and `dotnet build DaisyView.sln` before and after structural changes.
