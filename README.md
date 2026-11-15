# Binary Atlas desktop app

![Binary Atlas logo](branding/BinaryAtlas-logo.png)

Binary Atlas is a native Windows desktop workbench for static binary analysis. It is built as a WinForms application and opens local files directly; samples are not executed or uploaded.

## Run

Launch `BinaryAtlas.exe` from this folder. To rebuild it, run `Build.cmd`. The build uses the Windows .NET Framework C# compiler and has no NuGet dependencies.

Close Binary Atlas before rebuilding. A successful build keeps the current executable at `BinaryAtlas.exe` and archives the preceding one in `Previous Versions`, using its UTC build timestamp and a short SHA-256. To use an archived build with Ghidra, restore it alongside the `.engines` and `ghidra` folders.

Binary Atlas accepts individual files up to **4 GiB**. Opening a file uses buffered reads and runs in the background. Ghidra analysis needs temporary disk space for a copy of the input and its analysis database, and practical analysis time and memory use depend on the binary. For games, start with the executable or library you want to inspect.

## Analysis features

Without another engine installed, the app provides:

- PE, ELF, Mach-O, and raw-binary identification.
- PE imports/exports, PE/ELF/Mach-O sections, ELF program segments, entry-point metadata, and SHA-256.
- Printable ASCII strings, file offsets, and lightweight string-pattern indicators.
- Common x86/x86-64 instruction previews and heuristic function candidates, labeled as best-effort.
- Local notes, bookmarks, and JSON report export.

To enable full disassembly and decompilation after cloning the repository, download Ghidra 12.1.4 and the Windows x64 Temurin JDK 21.0.13+9 from their official release pages. Extract them beside `BinaryAtlas.exe` into `.engines/ghidra_12.1.4_PUBLIC` and `.engines/jdk-21.0.13+9`, respectively. The executable expects `support/analyzeHeadless.bat` in the Ghidra directory and `bin/java.exe` in the JDK directory. Keep the repository's `ghidra` script folder beside the executable. [Ghidra releases](https://github.com/NationalSecurityAgency/ghidra/releases) · [Temurin 21 releases](https://github.com/adoptium/temurin21-binaries/releases)

Opening a PE, ELF, or Mach-O file starts Ghidra in the background. Choose **Analyze** or press **F5** to run it manually. Java settings apply only to the Ghidra process.

### Analysis workspace

Open **Guide** between **Tools** and **Settings**, or press **F1**, for a searchable walkthrough of every view. The [guide source](Guide.md) is embedded in the executable and works offline.

- The workbench opens with a filterable function browser on the left and a listing above the decompiler on the right. Drag the splitters to resize the panes. Selecting a function updates the listing and decompiler together.
- Use **Window** to open a view, **Graph** for control flow or calls, and **Tools** for the AI Analyst. Tabs keep the listing available while you inspect references, strings, or memory.
- Double-click a string or instruction to browse its references. Double-click a reference to follow it. The Disassembly, Functions & pseudocode, and Hex views share the current location.
- Use **Go to** or **Ctrl+G** for a hexadecimal address or a file offset such as **file:0x200**. Use **Ctrl+F** to search project evidence or exact bytes. Select a hit to see why it matched and follow related references. **Alt+Left** and **Alt+Right** traverse navigation history.
- Select a function to see **Call graph** and **Control flow**. Double-click a node to jump to its code.
- Use **Rename**, **Comment**, and **Notes & bookmarks** to annotate the analysis. **Save project** stores a .batlas snapshot with the results and annotations. **Open project** restores it without running Ghidra. Hex and byte search require a matching copy of the original binary.
- With a new build analyzed, use **File → Compare earlier project** to inspect function matches and choose which eligible names, comments, and bookmarks to transfer. Save the current project to keep those changes.
- In **Types & signatures**, enter C declarations for structs, enums, and typedefs. Select a function to record a C signature, then choose **Apply in Ghidra** to refresh its pseudocode. The declarations and signatures are saved in the project.

Ghidra's export is bounded. The bridge exports up to 20,000 functions and caps instruction, reference, and block data. For files at least 64 MiB, the default pass limits initial decompilation to 96 functions or about 25 seconds, whichever comes first. **Analysis → Full Ghidra analysis** attempts up to 1,200 functions. The last standard report per mode is cached locally under `AnalysisSessions` and reused on reopen if the binary, bridge and annotation inputs match. **F5** runs a fresh pass.

### AI Analyst

Choose **AI overview** on the main toolbar to prepare a program summary. Review the evidence and select **Send**. **Next** lets you request explanations for groups of exported functions, with citations back to the workbench.

1. Select a function, instruction, or reference target and open **AI analyst** (Ctrl+Shift+A).
2. Choose **API key** to open **Settings** and enter a key for the current session. Select **Remember on this Windows account** to keep the key for future launches. An existing OPENAI_API_KEY also works.
3. Choose **Use selection** or use **Ask AI** from a project search result. Review or edit the excerpt before using **Send**, which transmits the question and preview to OpenAI's Responses API using GPT-5 mini.
4. Double-click an entry in **Citations** to inspect the corresponding project evidence. Copy the answer or add it as a draft in your notes, then review the draft before saving.

The analyst explains code and suggests annotations from the selected context. It does not send the binary file or run commands. Remembered keys are encrypted for the current Windows user and kept outside project files. **Forget key** removes the app's copy.

**Settings → Appearance** offers Atlas Blue (the default), Graphite, and Daylight. The theme applies immediately and is saved for future launches.

### Memory

Use **Memory** to browse the static file map or find a section, Ghidra label, function, string, virtual address, file offset, or exact hex byte sequence. Select a match to see its permissions and file bytes where available. Choose **Ask AI analyst** to attach that evidence to an editable prompt. From the analyst, **Find memory** can look up a hex address, a file offset such as file:0x200, or a name in double quotes.

The local search works without an API key. An OpenAI API key is needed for explanations. The Memory page reads the loaded binary on disk. Runtime values, process memory, and unnamed components without searchable evidence are outside this workflow.

## Scope

This is an independent workbench. Its built-in decoder covers a small subset of x86 and x86-64. Decompilation and full instruction analysis use the bundled Ghidra engine. Interactive debugging, firmware flashing, binary patch editing, and shared analysis databases are outside the current feature set. String matches and heuristic function candidates are leads for analyst review.

The source guide describes a much larger commercial platform; this app implements a desktop analysis workflow around the most useful static-analysis features and an optional mature analysis backend.

## License

Copyright (c) 2026 Antoine Becker. Binary Atlas is offered by Antoine Becker under the [PolyForm Strict License 1.0.0](LICENSE). The license is also available in the app under **Guide → Software license**.

Ghidra's [Apache License 2.0](Third%20Party%20License/Ghidra-LICENSE.txt) is in the `Third Party License` folder. For additional notices, see the `licenses` directory in the bundled Ghidra distribution and the `legal` directory in the bundled Temurin JDK.
