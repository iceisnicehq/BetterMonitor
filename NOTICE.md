# Credits and licenses

The Windows collector uses [unicode-normalization](https://crates.io/crates/unicode-normalization) and [tinyvec](https://crates.io/crates/tinyvec) to compare chat titles before display. The agent packages include their MIT and Unicode notices in `LICENSE-Normalization.txt`.

The complete portable package includes the unmodified TrafficMonitor V1.86 x64 Lite application, skins, translations and resources by Zhong Yang and contributors. The native add-on uses the V1.86 plugin interface header. The original TrafficMonitor copyright and Anti 996 License Version 1.0 (Draft) are included in **LICENSE** in each distributed package and in **plugin/vendor/LICENSE** in the repository. The taskbar preset and BetterMonitor agent plugin are distributed alongside the upstream application.

* [TrafficMonitor source at V1.86](https://github.com/zhongyang219/TrafficMonitor/tree/V1.86)
* [Official upstream release](https://github.com/zhongyang219/TrafficMonitor/releases/tag/V1.86)
* [Original license](https://github.com/zhongyang219/TrafficMonitor/blob/V1.86/LICENSE)

The plugin displays the Codex mark from LobeHub Icons, copyright 2023 LobeHub. The taskbar uses a coverage mask generated from the same vector used in the popup. Each package includes the MIT license in `LICENSE-LobeHub.txt`. [Pinned artwork](https://github.com/lobehub/lobe-icons/blob/7b99c6da401e58a966f9f6f3373b000be01b14ba/packages/static-svg/icons/codex.svg) · [License](assets/LICENSE-LobeHub.txt)

The legacy standalone UI uses the OpenAI mark from Simple Icons 11.15.0 under CC0. [Artwork](https://github.com/simple-icons/simple-icons/blob/11.15.0/icons/openai.svg) · [License](https://github.com/simple-icons/simple-icons/blob/11.15.0/LICENSE.md)

The BetterMonitor helper redistributes Microsoft.Web.WebView2 1.0.3650.58, including the managed Core and WPF assemblies and the x64 WebView2Loader native library. The package is obtained from the official NuGet HTTPS flat-container endpoint. Microsoft's required redistribution notice and license terms are included as **WebView2-NOTICE.txt** and **WebView2-LICENSE.txt** in the release and plugin packages. The WebView2 Runtime is a separate Microsoft component and is not included.

[ChatGPT Dot Orb](https://github.com/canyrtcn/chatgpt-dot-orb) informed the design of the embedded conversation and call controls. Copyright (c) 2026 canyrtcn / ChatGPT Dot Orb Contributors. [Upstream MIT license](https://github.com/canyrtcn/chatgpt-dot-orb/blob/main/LICENSE). BetterMonitor implements its own WPF and WebView2 integration. ChatGPT and Dot are provided by OpenAI.

The optional Codex reset announcement display uses the public [Codex Reset API](https://codex-reset.com/developers). Data: [codex-reset.com](https://codex-reset.com/). BetterMonitor converts supplied times to the local time zone, identifies unambiguous deadlines in the linked public post when needed, and labels tentative information separately. [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).

[CodeNotch](https://github.com/vinzdg/codenotch) inspired the allowance indicator. [Vorssaint Utils](https://github.com/vorssaint/vorssaint-utils) informed the provider integrations, agent dashboard and [directional shading of the glass](https://github.com/vorssaint/vorssaint-utils/blob/21781eed37f3344795974cf7c8a3cfc9eccc7e5a/Sources/Vorssaint/UI/Notch/NotchComponents.swift#L622-L675). [Kube’s study of glass refraction](https://kube.io/blog/liquid-glass-css-svg/) informed the Windows shader’s curved edge profile. [ClaudeUsageTray](https://github.com/jcyrio/ClaudeUsageTray) documented Windows Claude Desktop history locations. BetterMonitor is an independent project.
