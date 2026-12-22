# Third-Party Notices

EasyTier Desktop's own source code is original C# licensed under LGPL-3.0 (see `LICENSE`). It depends on or distributes the following third-party components. Versions match `Directory.Packages.props`, the native FFI fetch scripts, and the resolved NuGet dependency graph.

## Runtime and UI packages

### AwAUI 0.3.3 (MIT)

Packages used directly or transitively: `AwAUI`, `AwAUI.Desktop.App`, `AwAUI.Desktop`, `AwAUI.Desktop.Linux`, `AwAUI.Desktop.Windows`, `AwAUI.Desktop.macOS`, `AwAUI.Markup`, `AwAUI.Headless`, `AwAUI.DevTools`, `AwAUI.Controls`, `AwAUI.Css`, `AwAUI.Diagnostics`, `AwAUI.Foundation`, `AwAUI.Graphics`, `AwAUI.Hosting`, `AwAUI.Imaging`, `AwAUI.Layout`, `AwAUI.Localization`, `AwAUI.Localization.Json`, `AwAUI.MacOS`, `AwAUI.Platform`, `AwAUI.Render`, `AwAUI.Rhi.D3D11`, `AwAUI.Rhi.Gles`, `AwAUI.Rhi.Metal`, `AwAUI.Rhi.Vulkan`, `AwAUI.Scene`, `AwAUI.Svg`, `AwAUI.Tailwind`, `AwAUI.Text`, `AwAUI.Themes.Fluent`, `AwAUI.UI`, `AwAUI.Unicode`, `AwAUI.Wayland`, `AwAUI.Win32`, `AwAUI.X11`.

- License: MIT License (repository `LICENSE`; NuGet metadata carries no SPDX field but the project license is MIT)
- Copyright: Copyright (c) 2026 AwAUI
- Project: https://github.com/AwAUI/AwAUI

`AwAUI.Tailwind` 0.3.3 includes or is derived from the following MIT-licensed works (see its `THIRD-PARTY-NOTICES.txt`):

- Tailwind CSS v4.3.5 — Copyright (c) Tailwind Labs, Inc. — https://github.com/tailwindlabs/tailwindcss
- tw-animate-css v1.4.0 — Copyright (c) 2025 Wombosvideo — https://github.com/Wombosvideo/tw-animate-css
- tailwind-merge v3.7.0 — Copyright (c) 2021 Dany Castillo — https://github.com/dcastillo/tailwind-merge
- class-variance-authority v0.7.1 — Copyright (c) Joe Bell — https://github.com/joe-bell/cva

All are licensed under the MIT License text below.

### AwA.Arc / AwAUI.Arc 0.3.2 (MIT)

Packages: `AwAUI.Arc` (umbrella), `AwAUI.Arc.Core`, `AwAUI.Arc.Primitives`, `AwAUI.Arc.Extras`, `AwAUI.Arc.Tables`, `AwAUI.Arc.Charts`.

- License: MIT License
- Copyright: Copyright (c) 2026 AwA.Arc Contributors
- Project: https://github.com/AwAUI/AwA.Arc
- Upstream notices: https://github.com/AwAUI/AwA.Arc/blob/main/THIRD-PARTY-NOTICES.md

AwA.Arc incorporates or adapts the following works relevant to the parts used by this application:

- **Arc (`uiarc.dev`)** — design tokens, color presets, spring motion language, component/block patterns. MIT License, Copyright (c) 2026 Elia Kuratli — https://uiarc.dev
- **TKCode.Arc** — .NET architecture and implementations (OKLCH/OKLab gamut mapping, `ArcDesignTokens`, spring solver, gesture physics, text primitives, pixel presets, etc.). MIT License, Copyright (c) TKCode.Arc Contributors — https://github.com/AIDotNet/TKCode.Arc
- **AwAUI** — UI engine foundations. MIT License, Copyright (c) AwAUI Contributors — https://github.com/AwAUI/AwAUI
- **Lucide Icons (`lucide-static` v1.59.0)** — SVG path geometry in `ArcIcons` (used for all icons in this app). ISC License — https://lucide.dev

Lucide license text:

```text
ISC License

Copyright (c) for portions of Lucide are held by Cole Bemis 2013-2026 as part of Feather (MIT).
All other copyright (c) for Lucide are held by Lucide Contributors 2026.

Permission to use, copy, modify, and/or distribute this software for any purpose with or
without fee is hereby granted, provided that the above copyright notice and this permission
notice appear in all copies.

THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES WITH REGARD TO THIS
SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL
THE AUTHOR BE LIABLE FOR ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY
DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN ACTION OF
CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF OR IN CONNECTION WITH THE USE
OR PERFORMANCE OF THIS SOFTWARE.
```

### EasyTier FFI v2.7.1 and EasyTier upstream v2.7.1 (LGPL-3.0)

- Native library: `libeasytier_ffi.so` / `libeasytier_ffi.dylib` / `easytier_ffi.dll`, downloaded separately by `scripts/fetch-ffi.sh` or `scripts/fetch-ffi.ps1` (not committed to this repository).
- Distribution: https://github.com/710850609/easytier-ffi (release v2.7.1)
- ABI baseline: EasyTier upstream tag `v2.7.1` (commit `0d9c52b169dc2112687ddefcf571cd01d383193c`), https://github.com/EasyTier/EasyTier
- License: GNU Lesser General Public License v3.0 (LGPL-3.0); see `LICENSE` for the license text.
- The reference C header `native/include/easytier_ffi.h` is a documentation reconstruction from the upstream v2.7.1 FFI sources and cross-checked against the 2.6.4 header from `qteasytier/qtet-daemon`; it carries no separate license grant beyond the upstream project's license.

### Microsoft.Data.Sqlite 10.0.16 (MIT) and SQLite (Public Domain)

Packages: `Microsoft.Data.Sqlite`, `Microsoft.Data.Sqlite.Core` 10.0.16.

- License: MIT License
- Copyright: © Microsoft Corporation. All rights reserved.
- Project: https://docs.microsoft.com/dotnet/standard/data/sqlite/ (source: https://github.com/dotnet/dotnet)

Transitive SQLite packaging:

- `SQLitePCLRaw.bundle_e_sqlite3`, `SQLitePCLRaw.core`, `SQLitePCLRaw.lib.e_sqlite3`, `SQLitePCLRaw.provider.e_sqlite3` 2.1.14 — Apache License 2.0, Copyright 2014-2024 SourceGear, LLC — https://github.com/ericsink/SQLitePCL.raw
- SQLite itself is in the public domain: https://www.sqlite.org/copyright.html

### Tomlyn 2.11.6 (BSD-2-Clause)

- License: BSD 2-Clause ("Simplified") License
- Copyright: Alexandre Mutel
- Author: Alexandre Mutel
- Project: https://github.com/xoofx/Tomlyn — https://xoofx.github.io/Tomlyn/

### xUnit.net and test tooling

- `xunit` 2.9.3 and transitive `xunit.core`, `xunit.assert`, `xunit.analyzers` 1.18.0, `xunit.extensibility.core`, `xunit.extensibility.execution` — Apache License 2.0, Copyright (C) .NET Foundation — https://github.com/xunit/xunit
- `xunit.abstractions` 2.0.3 — Apache License 2.0 (upstream `license.txt`) — https://github.com/xunit/xunit
- `xunit.runner.visualstudio` 3.1.5 — Apache License 2.0, Copyright (C) .NET Foundation — https://github.com/xunit/visualstudio.xunit
- `Microsoft.NET.Test.Sdk` 18.13.0 — MIT License, © Microsoft Corporation. All rights reserved. — https://github.com/microsoft/vstest
- `Microsoft.TestPlatform.ObjectModel`, `Microsoft.TestPlatform.TestHost`, `Microsoft.CodeCoverage` 18.13.0 — MIT License, © Microsoft Corporation. All rights reserved. — https://github.com/microsoft/vstest

Test packages are build/test-time dependencies and are not required at runtime by the shipped app.

## License texts and links

### MIT License

Applies to AwAUI packages, AwAUI.Tailwind's included works (Tailwind CSS, tw-animate-css, tailwind-merge, class-variance-authority), AwA.Arc packages and its MIT-licensed incorporated works (Arc, TKCode.Arc, AwAUI), Microsoft.Data.Sqlite packages, and Microsoft.NET.Test.Sdk / Microsoft.TestPlatform / Microsoft.CodeCoverage.

```text
MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

Copyright notices for the MIT-licensed works above:

- Copyright (c) 2026 AwAUI
- Copyright (c) 2026 AwA.Arc Contributors
- Copyright (c) 2026 Elia Kuratli
- Copyright (c) TKCode.Arc Contributors
- Copyright (c) Tailwind Labs, Inc.
- Copyright (c) 2025 Wombosvideo
- Copyright (c) 2021 Dany Castillo
- Copyright (c) Joe Bell
- © Microsoft Corporation. All rights reserved.
- Copyright (C) .NET Foundation

### Apache License 2.0

Applies to xUnit.net packages (`xunit`, `xunit.core`, `xunit.assert`, `xunit.analyzers`, `xunit.abstractions`, `xunit.extensibility.*`, `xunit.runner.visualstudio`) and SQLitePCLRaw packages.

- License text: https://www.apache.org/licenses/LICENSE-2.0
- Copyright: Copyright (C) .NET Foundation (xUnit.net); Copyright 2014-2024 SourceGear, LLC (SQLitePCLRaw)

### BSD 2-Clause License

Applies to Tomlyn 2.11.6. License text: https://github.com/xoofx/Tomlyn/blob/main/license.txt (SPDX: `BSD-2-Clause`; NuGet: https://licenses.nuget.org/BSD-2-Clause). Copyright Alexandre Mutel.

### GNU Lesser General Public License v3.0

Applies to this project and to EasyTier FFI v2.7.1. The full license text is in `LICENSE`.

### ISC License

Applies to Lucide icon glyphs embedded in AwA.Arc. Full text is reproduced under "AwA.Arc / AwAUI.Arc 0.3.2" above. Copyright: portions held by Cole Bemis 2013-2026 as part of Feather (MIT); all other copyright held by Lucide Contributors 2026.
