# Binary Atlas Guide

## 01 · Start here
Binary Atlas reads a compiled file and shows what its bytes represent. Begin with a small program you built yourself so you can compare the analysis with code you know.

### Your first session
1. Choose File → Open binary (Ctrl+O). Pick the compiled file, such as a Windows .exe or .dll. A source file or installer archive is a different kind of input. For a large application, start with the individual executable or library you want to understand.
2. Wait for the file name to appear beneath the toolbar. Binary Atlas immediately reads file properties and shows a small preview. Use Program in the left pane to see the format and architecture.
3. Ghidra starts automatically for PE, ELF, and Mach-O files. Wait for the status bar to report completion. To start analysis manually or retry it, click Analyze or press F5. Ghidra reads a temporary copy of the file and returns results to the workbench.
4. Click a function on the left. The Listing shows its machine instructions. The Decompiler shows C-like pseudocode when it is available. Start by asking what the function reads, what it changes, and what it returns.
5. Open Strings and double-click familiar text to look for cross-references. Follow one reference back into the Listing. Inspect which function owns the instruction and what happens around it.
6. Rename a function once you understand it, add a short comment with your evidence, and use File → Save project to keep your analysis.

### What Ghidra does
Ghidra is the bundled analysis engine. Binary Atlas provides the Windows interface, navigation, saved projects, and the optional AI Analyst. You can run the normal workflow entirely inside Binary Atlas.

## 02 · Learn the workbench
### Menus and toolbars
File opens binaries and projects, saves work, and exports reports. Analysis runs Ghidra and lets you rename, comment, or edit types. Navigation jumps to addresses and revisits locations. Search opens symbol or byte search and the Memory view. Graph opens call and control-flow diagrams. Window opens individual views. Tools opens the AI Analyst. Guide opens this manual. Settings controls appearance and AI credentials.

Open and Save on the toolbar correspond to opening a binary and saving a project. Analyze runs the Ghidra bridge. The left and right arrows go back and forward. The text field and Go to button accept an address or file offset. References and Decompiler select their panes.

### Panes
The left pane contains Functions, Sections, and Program. The upper right pane contains Listing, Hex, and Control flow. The lower right pane contains Decompiler and related views, including Cross-references, Strings, Memory, Search, Imports & exports, Call graph, Types & signatures, Indicators, Notes & bookmarks, AI analyst, Settings, and Guide. Drag the dividers to change the space available to each pane. Use the menus to reach tabs farther along the tab strip.

The line beneath the toolbar shows the open file, format, and architecture. The bottom status bar reports progress, results, and errors. The lower pane can show a secondary view while you keep the listing visible above it.

## 03 · Inputs, formats, and Ghidra
### Choose the input
PE is the common Windows executable format for .exe and .dll files. ELF is common on Linux. Mach-O is used on macOS. A raw binary is a sequence of bytes without a recognized executable header. Raw data often needs architecture, base address, or format knowledge before instructions can be interpreted meaningfully.

Binary Atlas opens individual files up to 4 GiB. Opening reads the file in chunks and computes its SHA-256. Ghidra's analysis uses temporary disk space beside the app and may require substantially more time and memory than opening the file.

### Preview compared with analyzed results
While Ghidra runs, the built-in preview recognizes some common x86 and x86-64 instructions and proposes a few function candidates. For other inputs, use Analyze to start Ghidra manually. Keep the .engines and ghidra directories alongside BinaryAtlas.exe. The bundled Java runtime launches with Ghidra.

Ghidra interprets the file statically. The app does not launch the program, attach to a running process, or modify the input. The listing, graphs, and pseudocode reflect the bytes and analysis available at import time.

## 04 · Program, sections, and permissions
Program summarizes the file name, format, architecture, size, entry address, analysis engine, counts, and SHA-256. The entry point is where the loader starts execution. A linker or runtime startup routine may run before the application code you expect to find.

Sections are subdivisions described by an executable format. Segments describe ranges that a loader maps, especially in ELF. A typical executable has code, constants, and writable data in different ranges. Names vary by format and compiler.

### Read the columns
• Address is the start of the range in the static program's virtual address space.
• File offset is its start measured from the first byte on disk.
• File size counts bytes stored in the file. Memory size is the size of the mapped range. A zero-filled range can have memory size with no matching bytes in the file.
• R, W, and X mean read, write, and execute permissions recorded for the region.

Use Memory and Hex to examine a location from this map. A section name and permissions provide context for a byte range and help you decide whether to expect instructions or data there.

## 05 · Functions, Listing, and Decompiler
### Find and select a function
Functions lists routine names with their entry addresses. Use the filter at the bottom to find part of a name or address. Compiler-generated names such as FUN_140001000 tell you the address but little about the purpose. An external function is provided elsewhere, so its body may be outside the opened file.

### Read the Listing
Address is the instruction's location. Bytes are its encoding. Mnemonic is the operation name, such as MOV for a data move or CALL for a call. Operands identify registers, constants, or memory used by the instruction. Function identifies the owning routine when known. Comment shows your annotation at that location.

On x86-64, registers such as RAX hold values, while an operand like [RAX + 8] refers to memory at the computed address. A conditional jump can split the routine into two paths. The calling convention determines which registers and stack slots carry parameters and results, and it varies with platform and architecture.

### Read the Decompiler
The Decompiler converts instructions into readable C-like expressions. It infers variables, types, and control structures. Expressions and names can change when you add better type information. Check an important claim in the Listing, especially around calls, pointer arithmetic, and signed versus unsigned comparisons. Click a mapped pseudocode line to align the Listing, or double-click to jump.

Blank pseudocode can mean Ghidra has not analyzed the file, the function is external, or the bridge did not export pseudocode for that function.

## 06 · Addresses, hex, and navigation
### Two coordinate systems
A virtual address identifies a location in the program's mapped view. A file offset counts bytes from the beginning of the disk file. For a file-backed region, the offset often equals its file start plus the distance from its virtual start. The app uses available instruction mappings and section or segment data to translate.

For example, a region beginning at virtual address 0x140001000 and file offset 0x200 would map virtual address 0x140001010 to file offset 0x210. Some virtual addresses have no file offset. A runtime process can also load an image at a different base address.

### Jump and return
Press Ctrl+G, enter a hexadecimal address such as 0x140001000, and press Enter. Use file:0x200 to specify a disk offset explicitly. The app selects a suitable pane for the destination. Use Alt+Left and Alt+Right, or the toolbar arrows, to move through navigation history.

In Hex, each row shows its file offset, hexadecimal byte values, and an ASCII interpretation. A dot represents a byte that is not printable ASCII. Previous and Next move through the file by one displayed page. Hex needs the original binary, including when the analysis is opened from a saved project.

## 07 · Strings, imports, and exports
### Strings
This pane lists printable ASCII discovered in the file. It shows the text, disk offset, mapped virtual address if available, and a category assigned by a simple pattern match. Use strings as starting points for understanding messages, resource names, configuration keys, or file paths. Double-click a mapped string to look for references. An unmapped string opens in Hex.

A match can occur in a data table, a bundled resource, or unused bytes. A string alone does not establish that any code executes or uses it. Encoded, compressed, generated, or non-ASCII text can be absent from this view.

### Imports & exports
An import is a function or symbol the program expects another module to supply. The imported symbol and its library help explain which outside services the binary may use. An export is an entry offered to other programs or libraries. Binary Atlas's built-in import/export tables are strongest for PE files. Exports, symbol names, and a call's arguments all provide different evidence about behavior.

## 08 · Cross-references
A cross-reference connects an instruction to a location it references. A reference may be a call, jump, or access to code or data. Cross-references are useful when you know something about a destination, such as the text of a message, and want to find the instructions connected to it.

1. Analyze the file, then select an address. In Listing or Strings, double-click a row, or use the References toolbar button for the current location.
2. To selection lists references whose destination is the selected address. From selection lists references originating at that address.
3. Double-click a result. An incoming row takes you to the reference source. An outgoing row takes you to its destination.
4. Read the kind and owning function, then examine the surrounding Listing and Decompiler. Use Back to return to the location you started from.

Indirect calls and references computed at runtime may not resolve to a single target. The bridge also limits how many rows it exports. When a lookup is empty, try the function, a known call site, or another form of evidence.

## 09 · Search and Memory
### Search
Press Ctrl+F to open Search. Project evidence searches function names, pseudocode, instructions, strings, imports, exports, memory regions, symbols, comments, bookmarks, and notes in the loaded analysis. Try a symbol, a term such as graphics settings, or a question such as Where does this program load graphics settings? Exact locations and text rank ahead of partial matches. Why it matched shows which words or location produced each hit. Search works offline and shows up to 1,000 results.

Select a result to see related cross-references and the containing function when available. Double-click a result or a reference, or press Enter on it, to jump to the associated view. For example, if a string names a settings file, open an incoming reference to inspect where code uses it. Use Add to notes to keep the result and its references or Ask AI to prepare an editable excerpt. A text match is a lead. Check the references and surrounding function to establish what the program does.

Hex byte sequence finds exact bytes across the original file. For example, 4D 5A is a common PE file prefix on disk. Spaces between byte pairs are optional.

### Memory
Open Memory under Search or in the lower tabs. Show map lists sections and segments. Choose Name or string to find mapped regions, function names, Ghidra labels, or printable text. Virtual address searches a mapped address. File offset takes a position in the original file. Hex byte sequence searches the file for an exact pattern.

Select a result to see its address, file offset, region, permissions, and a short byte preview where the file backs that range. Open hex expands the byte view. References follows an available virtual address. Ask AI analyst attaches the selected evidence to an editable context preview.

Memory shows the file's static layout. It cannot show runtime allocations, stack or heap state, or values that change while a program runs.

## 10 · Control flow and call graphs
### Control flow
A basic block is a run of instructions that execute in order once entered. The control-flow graph shows blocks in the selected function with arrows for possible next blocks. Branches can split into paths and join again. An arrow returning to an earlier block may represent a loop. Double-click a block to open the corresponding instruction in Listing.

### Call graph
Call graph shows the selected function between its callers and callees. A caller invokes the current function. A callee is a function invoked from it. This helps you separate a helper routine from the larger operation that uses it. Double-click a node to navigate to its code. The call-site table below the graph lets you jump to the exact call instruction.

Both graphs use Ghidra's inferred relationships and the exported rows. A connection describes a possible static relationship; it does not show whether the connection was reached in a particular execution.

## 11 · Rename, comment, and bookmark
### Rename and comment
Select a known function and press F2 or choose Analysis → Rename function. Use a meaningful name based on what you have observed, such as parse_header or format_counter. Names must use C identifier characters, beginning with a letter or underscore. Use tentative names if there is still uncertainty.

Select an instruction and choose Analysis → Comment at address. Record evidence such as what field is read or why a branch appears to handle an error. Address comments stay attached to the selected location and appear in the Listing.

### Notes and bookmarks
Notes & bookmarks holds longer observations and locations to revisit. Bookmark selected address records the current location. Open bookmarks shows the list, and double-clicking an entry navigates to it. Save notes records per-file notes for a loose binary. When working in a project, Save project keeps your notes and bookmarks with the project.

## 12 · Types and function signatures
Types & signatures lets you describe data Ghidra cannot name from bytes alone. A struct groups fields in memory. An enum gives names to integer values. A typedef supplies an alias. A function signature describes its return type and parameters.

1. Analyze the file and select a function. Open Analysis → Types & signatures.
2. Add a C declaration in the upper editor. For example, a program you compiled might contain the following simple record:

typedef struct Counter {
    int count;
    int maximum;
} Counter;

3. Enter a C signature for the function currently selected. In a demo function that receives this record, a possible signature is int read_count(Counter *record). Choose Set signature to record it, or Apply in Ghidra to apply your edits and refresh the analysis.
4. Check the result in Decompiler and Listing. A type helps Ghidra interpret offsets, but a wrong field size, packing rule, pointer type, or argument count can make the output misleading.
5. Save the project to keep declarations and signatures. If Ghidra reports a type error, check spelling, semicolons, and whether the relevant declaration appears before a signature that uses it.

## 13 · Indicators and evidence
Indicators groups printable text that resembles network addresses, credentials, execution commands, or library names. These categories come from text patterns and can include ordinary labels, documentation, or resources.

Use the result's offset to see the original bytes, then use Strings and References to check how the text is used. A string can be a useful clue even when the code behind it is unavailable. Base conclusions on connected instructions, observed data, and corroborating context.

## 14 · Save, reopen, and export
### Save a project
File → Save project (Ctrl+S) writes a .batlas snapshot. It includes analysis results, names, comments, notes, bookmarks, declarations, signatures, and your current location. Save after a useful analysis pass so you can resume without waiting for Ghidra again.

### Reopen a project
File → Open project (Ctrl+Shift+O) restores the saved results. If prompted for the original binary, select the same file. Binary Atlas checks its size and SHA-256. You can browse saved results without it; Hex, byte search, and reanalysis require a matching original.

### Carry annotations to a newer build
Open and analyze the new build with Ghidra, then use File → Compare earlier project and choose the older .batlas file. Earlier functions shows byte matches, changed bodies with the same original symbol, and cases that need review. Annotation transfer shows the old value and destination for each eligible name, comment, or bookmark. Check the rows you want, choose Apply selected, and save the current project.

Between different builds, transfers require a unique match of the complete exported instruction bytes at the same offsets relative to the function entry. Annotations on instructions follow the corresponding relative offset. Changed functions, duplicate byte matches, and annotations without a mapped instruction need manual review. Existing current annotations are preserved. For copies with the same SHA-256, addresses and file offsets can be reused directly.

### Export a report
File → Export report produces JSON for review outside the app. Use Open project with a .batlas file to resume work. A report is a readable export of analysis data and may include strings, pseudocode, and your notes.

## 15 · AI Analyst
Open Tools → AI Analyst (Ctrl+Shift+A). The analyst can explain selected pseudocode, summarize references, and propose a name or comment based on the evidence you supply. It is optional for local analysis.

Choose AI overview on the main toolbar or Tools → AI code overview after analysis. Program summary samples key functions, imported libraries, exports, regions, and strings referenced by sampled functions. Review the context and choose Send for an explanation of what these pieces appear to do together. Use Next to work through every exported local function in groups of up to eight. Each group has its own preview and Send action. Save an answer to notes before moving on if you want to keep it. Functions without usable excerpts may need manual inspection.

1. Open Settings and enter your own OpenAI API key, or use a configured OPENAI_API_KEY. A key can be used for the session or stored encrypted for the current Windows account. Forget key removes the app's saved copy.
2. Select a function or instruction and choose Use selection. For a broad question, type it and choose Search project, review the local matches, and choose Ask AI on the most relevant result. From Memory, Ask AI analyst prepares a question with the selected location's evidence. Review the context preview and edit or remove any details you don't want to transmit.
3. Choose Explain function, Trace references, or Draft annotation, or type a question. Send shares the question and the visible text with OpenAI. The app uses GPT-5 mini. Local binary reads happen in Binary Atlas.
4. Open Citations and double-click a cited item to inspect it in the project. Only evidence IDs that were present in the preview you sent are linked. Check the cited code to judge whether it supports the explanation. Copy the response or choose Add to notes to keep a draft for reviewing and saving.

Find memory can look up a quoted name, a hexadecimal address, or a file:0x200 style offset mentioned in your question. For precise results, search Memory directly and select one match before asking for an explanation.

## 16 · Settings and shortcuts
Settings → Appearance offers Atlas Blue, Graphite, and Daylight. The theme changes immediately and is saved for future launches. Reset to default returns to Atlas Blue. Settings → AI Analyst manages the API credential. A remembered credential is encrypted for the current Windows user and is separate from project files.

### Keyboard shortcuts
• F1 opens Guide. Escape clears its search field when focused.
• Ctrl+O opens a binary. Ctrl+Shift+O opens a project. Ctrl+S saves a project.
• F5 runs Ghidra analysis. F2 renames the selected function.
• Ctrl+G focuses the address field. Alt+Left and Alt+Right move through history.
• Ctrl+F opens Search. Ctrl+Shift+A opens the AI Analyst.

## 17 · Troubleshooting and limits
### Ghidra does not start
Keep the executable, .engines, and ghidra folders together. Confirm the app can write temporary files beside the executable and that the disk has room for a copy of the binary and Ghidra's analysis data. Check the status bar or error dialog after choosing Analyze.

If Ghidra reports a locked database buffer or Java stack overflow, Binary Atlas starts a fresh recovery pass with stack analysis disabled. The status bar and Program view identify recovery results. Stack-variable information may be incomplete. If analysis fails, the dialog gives the path to the diagnostic log in AnalysisSessions.

### Results look incomplete
For inputs of 64 MiB or larger, Binary Atlas uses a fast pseudocode preview. It still runs Ghidra's normal auto-analysis and exports the listing, functions, and references. It attempts pseudocode for up to 96 functions and stops starting new ones after 25 seconds. Use Analysis → Full Ghidra analysis for the larger pseudocode pass. Reopening the most recently analyzed binary for each mode can restore cached results when the input and analysis options match. F5 always runs a fresh analysis.

This can happen with raw files, stripped symbols, indirect calls, or large inputs. Ghidra may identify fewer names than you expect. The app reports when the export reaches its limits. The bridge exports up to 20,000 functions and attempts decompilation for the first 1,200. Instruction, reference, and block lists are bounded. Search can help you reach specific evidence within the available results.

### The same number gives different results
Check whether it is a file offset or a virtual address. Try 0x… for a virtual address and file:0x… for a disk offset in Go to. In Memory, pick the matching mode explicitly.

### AI answers are unavailable
Open Settings → AI Analyst and choose Test connection to check whether OpenAI accepts your key and the project can see GPT-5 mini. The test sends no project data. For a quota error when sending a question, check API billing and usage on the OpenAI Platform.
Check that you entered a usable API key and have network access. A quota or rate error can also stop a request. Search, Ghidra analysis, navigation, project files, and this Guide work independently of the AI service.

### Find a useful next step
Start from a known function, import, or string, open its references, and examine one short path. Record what you verified. This workflow gives you a reliable starting point even when a large program has thousands of unnamed functions.
