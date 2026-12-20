# Windows runtime dependency source

The MSYS2 source packages here preserve the upstream source, PKGBUILD recipes
and distribution patches for the Windows runtime libraries. The MSYS2 mingw64
winpthreads library is version 14.0.0.r598.ge3d18511f-1, licensed under MIT and
BSD-3-Clause. Its recipe, metadata and upstream license are in
winpthreads-recipe/. Download the exact source package at
https://mirror.msys2.org/mingw/sources/mingw-w64-winpthreads-14.0.0.r598.ge3d18511f-1.src.tar.zst
and verify it using winpthreads-source.SHA256SUMS in this directory.
The recipe checks out upstream commit e3d18511f9759d455cae20c34703eea4a0723cf3.
