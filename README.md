<h1 align="center">
  <img src="branding/BinaryAtlas-logo.png" width="72" alt=""><br>
  Binary Atlas
</h1>

<p align="center">
  A Windows workbench for static binary analysis, built by Antoine Becker in C# and WinForms.
</p>

<p align="center">
  <a href="#what-i-built">Engineering highlights</a> ·
  <a href="#run-on-windows">Run on Windows</a> ·
  <a href="Guide.md">User guide</a>
</p>

## Explain it like I'm five

Imagine someone hands you a machine with no manual and no blueprints. How could you figure out what makes a warning light turn on without switching on the machine?

**Binary Atlas is like an X-ray machine and an interactive map for computer programs.** When developers turn code into an application, many of the names and notes that made it easy to read disappear. Binary Atlas lets you look inside the finished file and follow the connections between the instructions that remain.

Say you want to know when a device will display `LOW BATTERY`. Find those words in the file, follow them to the instructions that use them, then check which battery levels trigger the warning. You can do all of that without running the program or having its original source code.

Think of it as **Google Maps for the inside of a computer program.** With [Ghidra](#enable-ghidra) connected, you can see the machine instructions alongside a more readable version of the same logic.

![Binary Atlas showing BatteryStatus in the function browser, an annotated x86-64 function in the listing and Ghidra pseudocode below](docs/images/workbench.png)

## Does 20% count as low battery?

**Yes.** In this example, `BatteryStatus` returns `LOW BATTERY` from **6% through 20%**. I built a small x64 DLL for this walkthrough and inspected it without running it.

1. **Find the message.** In **Strings**, double-click `LOW BATTERY` at `0x18002020`. **Cross-references** shows one instruction that uses it. Follow the reference to `0x1800101a` in `BatteryStatus`.
2. **Check the boundary.** The first comparison sends values of 5 or less to `CHARGE NOW`. The next compares the input with `0x14` (20). The `JBE` instruction means “jump if below or equal,” so 20 takes the low-battery branch. At 21, the function returns `BATTERY OK`.
3. **Record the finding.** Choose **Graph → Control flow** and double-click the block at `18001005` to revisit the second comparison. Use **Analysis → Comment at address** to note the threshold, then **Ctrl+S** to save the project.

![Control-flow graph for BatteryStatus. Two comparisons lead to three possible return paths. The lower-right block loads the LOW BATTERY string.](docs/images/battery-flow.png)

<details>
<summary>Try the same logic with your own DLL</summary>

Save this equivalent function as `Battery.c`. In an **x64 Native Tools Command Prompt for Visual Studio**, run `cl /nologo /LD /O2 Battery.c /link /OUT:Battery.dll`. Open the DLL with [Ghidra configured](#enable-ghidra) and select `BatteryStatus`. Your compiler may choose different addresses and instructions.

```c
__declspec(dllexport) const char *BatteryStatus(unsigned int percent)
{
    if (percent <= 5)  return "CHARGE NOW";
    if (percent <= 20) return "LOW BATTERY";
    return "BATTERY OK";
}
```

</details>

## What I built

I wrote the file readers, instruction preview, linked views, search, annotation tools and project comparison in C#. **Ghidra** provides the full disassembly, function analysis, cross-references and decompilation. My Java script exports those results from headless Ghidra for the workbench to display.

| Engineering problem | Implementation |
| --- | --- |
| Inspect a file before analysis finishes | [BinaryAtlas.cs](BinaryAtlas.cs) reads in chunks, computes SHA-256, identifies PE, ELF, Mach-O and raw files, and extracts strings and format-specific metadata. |
| Keep the same location across views | [Workspace.cs](Workspace.cs) maps addresses to file offsets and links the listing, hex view, pseudocode and graphs. [EvidenceSearch.cs](EvidenceSearch.cs) searches project evidence or exact bytes. |
| Bring analysis back into the UI | [ExportAnalysis.java](ghidra/ExportAnalysis.java) exports instructions, basic blocks, references and pseudocode line mappings. [Workbench.cs](Workbench.cs) coordinates the panes as you navigate. |
| Preserve notes when code moves | [ProjectComparison.cs](ProjectComparison.cs) compares complete function bodies using instruction bytes and relative offsets. Across compatible builds, only unique exact matches qualify for transfer. |

With a new build open, choose **File → Compare earlier project**. Review the matches and choose which names, comments and bookmarks to transfer. If a function keeps its name but its instructions change, Binary Atlas flags it for review.

## Run on Windows

1. [Download the repository ZIP](https://github.com/tld09/Binary-Atlas/archive/refs/heads/main.zip) and extract it to a writable folder, or clone this repository.
2. Launch [`BinaryAtlas.exe`](BinaryAtlas.exe) from the root. Press **Ctrl+O** to inspect a file or **F1** for the [offline guide](Guide.md). The built-in tools work without Java, Ghidra or an API key.
3. To build from source, close the app and run [`Build.cmd`](Build.cmd). It uses the Windows .NET Framework C# compiler with no NuGet dependencies. It archives the previous executable in `Previous Versions`.

### Enable Ghidra

The repository includes the Java bridge. Download [Ghidra 12.1.4](https://github.com/NationalSecurityAgency/ghidra/releases/tag/Ghidra_12.1.4_build) and [Temurin JDK 21.0.13+9](https://github.com/adoptium/temurin21-binaries/releases/tag/jdk-21.0.13%2B9) (Windows x64 JDK ZIP) separately. Extract them so these paths exist relative to the repository root.

```text
BinaryAtlas.exe
ghidra/ExportAnalysis.java
.engines/ghidra_12.1.4_PUBLIC/support/analyzeHeadless.bat
.engines/jdk-21.0.13+9/bin/java.exe
.engines/jdk-21.0.13+9/bin/javac.exe
```

Opening a PE, ELF or Mach-O file starts background analysis or restores a matching cached report. **F5** runs a fresh pass. Allow disk space for a temporary input copy, Ghidra’s database and the local report cache under `AnalysisSessions`.

## Scope and privacy

- **Static analysis only.** Binary Atlas reads files up to 4 GiB without executing or modifying them. The built-in decoder covers a subset of x86 and x86-64. Function candidates are heuristic. The Memory view reads bytes from the file on disk.
- **Analysis limits.** The bridge exports up to 20,000 functions and caps instruction, reference and block counts. For inputs of 64 MiB or more, the initial pseudocode pass targets up to 96 functions or about 25 seconds. **Analysis → Full Ghidra analysis** attempts up to 1,200 functions.
- **Saved work.** A `.batlas` project restores analysis and annotations offline. Hex and byte search require a matching copy of the original file. Treat projects, reports and cached analysis as sensitive if the input is private.
- **Optional AI Analyst.** **Ctrl+Shift+A** opens the [analyst](Analyst.cs). Review the excerpt before choosing **Send**, which transmits the question and visible context to OpenAI. The binary file stays local. Use a session key in **Settings** or `OPENAI_API_KEY`.

## License

Copyright © 2026 Antoine Becker. Binary Atlas uses the [PolyForm Strict License 1.0.0](LICENSE). See [Ghidra’s Apache License 2.0](Third%20Party%20License/Ghidra-LICENSE.txt) and the notices in the separate Ghidra and Temurin distributions.
