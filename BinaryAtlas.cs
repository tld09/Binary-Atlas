using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyCopyright("Copyright (c) 2026 Antoine Becker")]

namespace BinaryAtlas
{
    public sealed class SectionInfo
    {
        public string Name { get; set; }
        public string Kind { get; set; }
        public long Offset { get; set; }
        public long FileSize { get; set; }
        public long VirtualSize { get; set; }
        public ulong Address { get; set; }
        public bool Readable { get; set; }
        public bool Writable { get; set; }
        public bool Executable { get; set; }
        public string Permissions { get { return (Readable ? "R" : "-") + (Writable ? "W" : "-") + (Executable ? "X" : "-"); } }
    }

    public sealed class StringInfo
    {
        public long Offset { get; set; }
        public ulong? Address { get; set; }
        public string Section { get; set; }
        public string Value { get; set; }
        public string Kind { get; set; }
    }

    public sealed class ImportInfo { public string Library { get; set; } public string Symbol { get; set; } }
    public sealed class FunctionInfo { public string Name { get; set; } public string Address { get; set; } public long Size { get; set; } public string Pseudocode { get; set; } public string Signature { get; set; } public List<CodeLine> Lines { get; set; } public bool External { get; set; } }
    public sealed class InstructionInfo { public string Address { get; set; } public string Bytes { get; set; } public string Mnemonic { get; set; } public string Operands { get; set; } public string Function { get; set; } public string FunctionAddress { get; set; } public long? FileOffset { get; set; } }
    public sealed class CallEdgeInfo { public string Caller { get; set; } public string Callee { get; set; } public string Address { get; set; } public string CallerAddress { get; set; } public string CalleeAddress { get; set; } }

    public sealed class AnalysisModel
    {
        public string Path;
        public string Name;
        public string Format;
        public string FormatDetail;
        public string Architecture;
        public string Endianness;
        public string Hash;
        public string Engine;
        public string EngineMessage;
        public ulong? EntryPoint;
        public long Size;
        public List<SectionInfo> Sections = new List<SectionInfo>();
        public List<SectionInfo> Segments = new List<SectionInfo>();
        public List<StringInfo> Strings = new List<StringInfo>();
        public List<ImportInfo> Imports = new List<ImportInfo>();
        public List<string> Exports = new List<string>();
        public List<FunctionInfo> Functions = new List<FunctionInfo>();
        public List<InstructionInfo> Instructions = new List<InstructionInfo>();
        public List<CallEdgeInfo> CallEdges = new List<CallEdgeInfo>();
        public List<CrossReference> References = new List<CrossReference>();
        public List<CodeBlockInfo> Blocks = new List<CodeBlockInfo>();
        public bool ResultsLimited;
        public List<MemorySymbol> MemorySymbols = new List<MemorySymbol>();
        public string Warning;
    }

    internal sealed class BinaryInput : IDisposable
    {
        private readonly FileStream stream;
        private readonly byte[] page = new byte[64 * 1024];
        private long pageStart = -1;
        private int pageLength;
        internal readonly long Length;

        internal BinaryInput(string path)
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Length = stream.Length;
        }

        internal byte this[long offset]
        {
            get
            {
                if (offset < 0 || offset >= Length) throw new EndOfStreamException();
                if (offset < pageStart || offset - pageStart >= pageLength)
                {
                    pageStart = offset / page.Length * page.Length;
                    pageLength = Read(pageStart, page, page.Length);
                }
                return page[(int)(offset - pageStart)];
            }
        }

        internal int Read(long offset, byte[] buffer, int count)
        {
            int wanted = (int)Math.Min(count, Length - offset);
            stream.Position = offset;
            int read = 0;
            while (read < wanted)
            {
                int n = stream.Read(buffer, read, wanted - read);
                if (n == 0) throw new EndOfStreamException("The input file changed while it was being read.");
                read += n;
            }
            return read;
        }

        internal string ComputeHash()
        {
            stream.Position = 0;
            using (SHA256 sha = SHA256.Create())
                return BinaryAnalyzer.HexDigest(sha.ComputeHash(stream));
        }

        public void Dispose() { stream.Dispose(); }
    }

    public static class BinaryAnalyzer
    {
        public const long MaxInputSize = 4L * 1024 * 1024 * 1024;

        internal static string HexDigest(byte[] hash)
        {
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        }

        private static ushort U16(BinaryInput b, long p, bool le)
        {
            if (p < 0 || p + 2 > b.Length) return 0;
            return le ? (ushort)(b[p] | b[p + 1] << 8) : (ushort)(b[p] << 8 | b[p + 1]);
        }
        private static uint U32(BinaryInput b, long p, bool le)
        {
            if (p < 0 || p + 4 > b.Length) return 0;
            if (le) return (uint)(b[p] | b[p + 1] << 8 | b[p + 2] << 16 | b[p + 3] << 24);
            return (uint)(b[p] << 24 | b[p + 1] << 16 | b[p + 2] << 8 | b[p + 3]);
        }
        private static ulong U64(BinaryInput b, long p, bool le)
        {
            if (p < 0 || p + 8 > b.Length) return 0;
            ulong v = 0;
            if (le) for (int i = 7; i >= 0; i--) v = (v << 8) | b[p + i];
            else for (int i = 0; i < 8; i++) v = (v << 8) | b[p + i];
            return v;
        }
        private static string Ascii(BinaryInput b, long p, int n)
        {
            if (p < 0 || p >= b.Length) return "";
            int count = (int)Math.Min(n, b.Length - p);
            var buffer = new byte[count];
            return Encoding.ASCII.GetString(buffer, 0, b.Read(p, buffer, count));
        }
        private static string ZString(BinaryInput b, long p, int max)
        {
            if (p < 0 || p >= b.Length) return "";
            long end = p;
            while (end < b.Length && end - p < max && b[end] != 0) end++;
            return Ascii(b, p, (int)(end - p));
        }
        private static long ClampOffset(ulong value, long length)
        {
            return value >= (ulong)length ? -1 : (long)value;
        }

        public static AnalysisModel Load(string path)
        {
            using (var input = new BinaryInput(path))
            {
                if (input.Length > MaxInputSize)
                    throw new InvalidOperationException("Binary Atlas accepts files up to 4 GiB. Open an individual executable or library from larger game packages.");
                var model = new AnalysisModel { Path = path, Name = Path.GetFileName(path), Size = input.Length };
                model.Hash = input.ComputeHash();
                if (!ParsePE(model, input) && !ParseELF(model, input) && !ParseMachO(model, input))
                {
                    model.Format = input.Length >= 2 && input[0] == 0x4d && input[1] == 0x5a ? "DOS / unrecognized PE" : "Raw binary";
                    model.FormatDetail = "No supported executable header was identified";
                    model.Architecture = "Unknown";
                    model.Endianness = "Unknown";
                }
                ScanStrings(model, input);
                AddHeuristicFunctions(model, input);
                BuildPreview(model, input);
                return model;
            }
        }

        private static bool ParsePE(AnalysisModel m, BinaryInput b)
        {
            if (b.Length < 64 || b[0] != 0x4d || b[1] != 0x5a) return false;
            long pe = U32(b, 0x3c, true);
            if (pe + 24 > b.Length || Ascii(b, pe, 4) != "PE\0\0") return false;
            ushort machine = U16(b, pe + 4, true), sectionCount = U16(b, pe + 6, true), optionalSize = U16(b, pe + 20, true);
            long optional = pe + 24;
            ushort magic = U16(b, optional, true);
            bool is64 = magic == 0x20b, is32 = magic == 0x10b;
            ulong imageBase = is64 ? U64(b, optional + 24, true) : U32(b, optional + 28, true);
            ulong entryRva = U32(b, optional + 16, true);
            long table = optional + optionalSize;
            m.Format = "PE"; m.FormatDetail = "Portable Executable";
            m.Architecture = MachineName(machine); m.Endianness = "Little-endian";
            m.EntryPoint = imageBase + entryRva;
            for (int i = 0; i < Math.Min((int)sectionCount, 512); i++)
            {
                long p = table + i * 40;
                if (p + 40 > b.Length) break;
                string name = ZString(b, p, 8);
                uint virtualSize = U32(b, p + 8, true), rva = U32(b, p + 12, true), rawSize = U32(b, p + 16, true), raw = U32(b, p + 20, true), flags = U32(b, p + 36, true);
                m.Sections.Add(new SectionInfo { Name = String.IsNullOrEmpty(name) ? "section_" + i : name, Kind = "PE section", Address = imageBase + rva, Offset = raw, FileSize = rawSize, VirtualSize = virtualSize, Readable = (flags & 0x40000000) != 0, Writable = (flags & 0x80000000) != 0, Executable = (flags & 0x20000000) != 0 });
            }
            Func<ulong, long> rvaToOffset = delegate(ulong rva)
            {
                foreach (SectionInfo s in m.Sections)
                {
                    ulong start = s.Address - imageBase, end = start + (ulong)Math.Max(s.VirtualSize, s.FileSize);
                    if (rva >= start && rva < end)
                    {
                        ulong off = (ulong)s.Offset + rva - start;
                        return off < (ulong)s.Offset + (ulong)s.FileSize ? ClampOffset(off, b.Length) : -1;
                    }
                }
                return -1;
            };
            long directoryBase = optional + (is64 ? 112 : 96);
            if (optionalSize >= (is64 ? 120 : 104))
            {
                uint exportRva = U32(b, directoryBase, true);
                long export = rvaToOffset(exportRva);
                if (export >= 0 && export + 40 <= b.Length)
                {
                    uint count = U32(b, export + 24, true), namesRva = U32(b, export + 32, true);
                    long names = rvaToOffset(namesRva);
                    if (names >= 0) for (int i = 0; i < Math.Min((int)count, 2000); i++)
                    {
                        long no = rvaToOffset(U32(b, names + i * 4, true));
                        if (no >= 0) m.Exports.Add(ZString(b, no, 256));
                    }
                }
                uint importRva = U32(b, directoryBase + 8, true);
                long imports = rvaToOffset(importRva);
                if (imports >= 0)
                {
                    int width = is64 ? 8 : 4;
                    for (int n = 0; n < 256 && imports + n * 20 + 20 <= b.Length; n++)
                    {
                        long p = imports + n * 20;
                        uint original = U32(b, p, true), nameRva = U32(b, p + 12, true), first = U32(b, p + 16, true);
                        if (original == 0 && nameRva == 0 && first == 0) break;
                        long dllOffset = rvaToOffset(nameRva);
                        string dll = dllOffset < 0 ? "unknown library" : ZString(b, dllOffset, 256);
                        long thunk = rvaToOffset(original != 0 ? original : first);
                        if (thunk < 0) { m.Imports.Add(new ImportInfo { Library = dll, Symbol = "unresolved import table" }); continue; }
                        for (int k = 0; k < 512 && thunk + (k + 1) * width <= b.Length; k++)
                        {
                            ulong value = is64 ? U64(b, thunk + k * width, true) : U32(b, thunk + k * width, true);
                            if (value == 0) break;
                            bool ordinal = is64 ? (value & 0x8000000000000000UL) != 0 : (value & 0x80000000UL) != 0;
                            ulong namePtr = value & (is64 ? 0x7fffffffffffffffUL : 0x7fffffffUL);
                            long nameOffset = ordinal ? -1 : rvaToOffset(namePtr);
                            string symbol = ordinal ? "ordinal " + (value & 0xffff).ToString() : nameOffset < 0 ? "unresolved symbol" : ZString(b, nameOffset + 2, 256);
                            m.Imports.Add(new ImportInfo { Library = dll, Symbol = symbol });
                        }
                    }
                }
            }
            return true;
        }

        private static string MachineName(ushort machine)
        {
            switch (machine)
            {
                case 0x014c: return "x86"; case 0x8664: return "x86-64"; case 0x01c0: case 0x01c4: return "ARM";
                case 0xaa64: return "ARM64"; case 0x0166: return "MIPS"; case 0x01f0: return "PowerPC"; default: return "Machine 0x" + machine.ToString("X4");
            }
        }

        private static bool ParseELF(AnalysisModel m, BinaryInput b)
        {
            if (b.Length < 52 || b[0] != 0x7f || Ascii(b, 1, 3) != "ELF") return false;
            bool is64 = b[4] == 2, le = b[5] == 1;
            if ((!is64 && b[4] != 1) || (!le && b[5] != 2)) return false;
            ushort machine = U16(b, 18, le);
            m.Format = "ELF"; m.FormatDetail = "Executable and Linkable Format"; m.Architecture = ElfMachine(machine); m.Endianness = le ? "Little-endian" : "Big-endian";
            m.EntryPoint = is64 ? U64(b, 24, le) : U32(b, 24, le);
            ulong shoff = is64 ? U64(b, 40, le) : U32(b, 32, le), phoff = is64 ? U64(b, 32, le) : U32(b, 28, le);
            ushort shentsize = U16(b, is64 ? 58 : 46, le), shnum = U16(b, is64 ? 60 : 48, le), shstr = U16(b, is64 ? 62 : 50, le);
            ushort phentsize = U16(b, is64 ? 54 : 42, le), phnum = U16(b, is64 ? 56 : 44, le);
            List<ulong> nameOffsets = new List<ulong>(); List<uint> typeCodes = new List<uint>();
            for (int i = 0; i < Math.Min((int)shnum, 2048); i++)
            {
                ulong p64 = shoff + (ulong)i * shentsize; if (shentsize == 0 || shoff > (ulong)b.Length || p64 + shentsize > (ulong)b.Length) break;
                long p = (long)p64;
                uint name = U32(b, p, le), type = U32(b, p + 4, le);
                ulong flags = is64 ? U64(b, p + 8, le) : U32(b, p + 8, le), address = is64 ? U64(b, p + 16, le) : U32(b, p + 12, le);
                ulong offset = is64 ? U64(b, p + 24, le) : U32(b, p + 16, le), size = is64 ? U64(b, p + 32, le) : U32(b, p + 20, le);
                nameOffsets.Add(name); typeCodes.Add(type);
                SectionInfo s = new SectionInfo { Name = "section_" + i, Kind = ElfSectionType(type), Address = address, Offset = offset > Int64.MaxValue ? 0 : (long)offset, FileSize = type == 8 ? 0 : size > Int64.MaxValue ? 0 : (long)size, VirtualSize = size > Int64.MaxValue ? 0 : (long)size, Readable = (flags & 2) != 0, Writable = (flags & 1) != 0, Executable = (flags & 4) != 0 };
                m.Sections.Add(s);
            }
            if (shstr < m.Sections.Count)
            {
                SectionInfo table = m.Sections[shstr];
                foreach (int i in Indexes(m.Sections.Count))
                {
                    ulong nameOffset = nameOffsets[i];
                    ulong at = (ulong)table.Offset + nameOffset;
                    if (at < (ulong)b.Length) { string value = ZString(b, (long)at, 256); if (!String.IsNullOrEmpty(value)) m.Sections[i].Name = value; }
                }
            }
            for (int i = 0; i < Math.Min((int)phnum, 512); i++)
            {
                ulong p64 = phoff + (ulong)i * phentsize; if (phentsize == 0 || phoff > (ulong)b.Length || p64 + phentsize > (ulong)b.Length) break;
                long p = (long)p64; uint type = U32(b, p, le), flags = is64 ? U32(b, p + 4, le) : U32(b, p + 24, le);
                ulong offset = is64 ? U64(b, p + 8, le) : U32(b, p + 4, le), address = is64 ? U64(b, p + 16, le) : U32(b, p + 8, le);
                ulong fileSize = is64 ? U64(b, p + 32, le) : U32(b, p + 16, le), memSize = is64 ? U64(b, p + 40, le) : U32(b, p + 20, le);
                m.Segments.Add(new SectionInfo { Name = ElfProgramType(type), Kind = "ELF segment", Address = address, Offset = offset > Int64.MaxValue ? 0 : (long)offset, FileSize = fileSize > Int64.MaxValue ? 0 : (long)fileSize, VirtualSize = memSize > Int64.MaxValue ? 0 : (long)memSize, Readable = (flags & 4) != 0, Writable = (flags & 2) != 0, Executable = (flags & 1) != 0 });
            }
            return true;
        }
        private static IEnumerable<int> Indexes(int count) { for (int i = 0; i < count; i++) yield return i; }
        private static string ElfMachine(ushort m)
        {
            switch (m) { case 3: return "x86"; case 8: return "MIPS"; case 20: return "PowerPC"; case 21: return "PowerPC64"; case 40: return "ARM"; case 62: return "x86-64"; case 183: return "ARM64"; case 243: return "RISC-V"; default: return "Machine " + m; }
        }
        private static string ElfSectionType(uint t)
        {
            switch (t) { case 1: return "PROGBITS"; case 2: return "SYMTAB"; case 3: return "STRTAB"; case 4: return "RELA"; case 6: return "DYNAMIC"; case 7: return "NOTE"; case 8: return "NOBITS"; case 9: return "REL"; case 11: return "DYNSYM"; default: return "ELF type " + t; }
        }
        private static string ElfProgramType(uint t)
        {
            switch (t) { case 0: return "NULL"; case 1: return "LOAD"; case 2: return "DYNAMIC"; case 3: return "INTERP"; case 4: return "NOTE"; case 6: return "PHDR"; case 7: return "TLS"; default: return "TYPE " + t; }
        }

        private static bool ParseMachO(AnalysisModel m, BinaryInput b)
        {
            if (b.Length < 28) return false;
            bool le, is64;
            if (b[0] == 0xce && b[1] == 0xfa && b[2] == 0xed && b[3] == 0xfe) { le = true; is64 = false; }
            else if (b[0] == 0xcf && b[1] == 0xfa && b[2] == 0xed && b[3] == 0xfe) { le = true; is64 = true; }
            else if (b[0] == 0xfe && b[1] == 0xed && b[2] == 0xfa && b[3] == 0xce) { le = false; is64 = false; }
            else if (b[0] == 0xfe && b[1] == 0xed && b[2] == 0xfa && b[3] == 0xcf) { le = false; is64 = true; }
            else return false;
            uint cpu = U32(b, 4, le), ncmds = U32(b, 16, le);
            m.Format = "Mach-O"; m.FormatDetail = "Mach Object executable"; m.Endianness = le ? "Little-endian" : "Big-endian";
            m.Architecture = cpu == 7 ? "x86" : cpu == 0x01000007 ? "x86-64" : cpu == 12 ? "ARM" : cpu == 0x0100000c ? "ARM64" : "CPU 0x" + cpu.ToString("X");
            long p = is64 ? 32 : 28;
            for (int i = 0; i < Math.Min((int)ncmds, 4096) && p + 8 <= b.Length; i++)
            {
                uint cmd = U32(b, p, le), size = U32(b, p + 4, le); if (size < 8 || p + size > b.Length) break;
                if ((!is64 && cmd == 1) || (is64 && cmd == 0x19))
                {
                    string name = ZString(b, p + 8, 16); ulong address = is64 ? U64(b, p + 24, le) : U32(b, p + 24, le), mem = is64 ? U64(b, p + 32, le) : U32(b, p + 28, le);
                    ulong offset = is64 ? U64(b, p + 40, le) : U32(b, p + 32, le), sizeFile = is64 ? U64(b, p + 48, le) : U32(b, p + 36, le);
                    uint prot = U32(b, p + (is64 ? 60 : 44), le);
                    m.Segments.Add(new SectionInfo { Name = String.IsNullOrEmpty(name) ? "SEGMENT" : name, Kind = "Mach-O segment", Address = address, Offset = (long)Math.Min(offset, (ulong)Int64.MaxValue), FileSize = (long)Math.Min(sizeFile, (ulong)Int64.MaxValue), VirtualSize = (long)Math.Min(mem, (ulong)Int64.MaxValue), Readable = (prot & 1) != 0, Writable = (prot & 2) != 0, Executable = (prot & 4) != 0 });
                    uint count = U32(b, p + (is64 ? 64 : 48), le); long secBase = p + (is64 ? 72 : 56); int secSize = is64 ? 80 : 68;
                    for (int j = 0; j < Math.Min((int)count, 2048); j++)
                    {
                        long q = secBase + j * secSize; if (q + secSize > p + size) break;
                        string sectionName = ZString(b, q, 16); ulong sectionAddr = is64 ? U64(b, q + 32, le) : U32(b, q + 32, le), sectionSize = is64 ? U64(b, q + 40, le) : U32(b, q + 36, le);
                        uint sectionOffset = U32(b, q + (is64 ? 48 : 40), le), sectionFlags = U32(b, q + (is64 ? 64 : 56), le);
                        m.Sections.Add(new SectionInfo { Name = String.IsNullOrEmpty(sectionName) ? "section_" + j : sectionName, Kind = "Mach-O section", Address = sectionAddr, Offset = sectionOffset, FileSize = (long)Math.Min(sectionSize, (ulong)Int64.MaxValue), VirtualSize = (long)Math.Min(sectionSize, (ulong)Int64.MaxValue), Readable = true, Writable = (prot & 2) != 0, Executable = (prot & 4) != 0 || (sectionFlags & 0x80000000) != 0 });
                    }
                }
                p += size;
            }
            return true;
        }

        private static string Classify(string s)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(s, @"https?://|ftp://|\b(?:\d{1,3}\.){3}\d{1,3}\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "NETWORK";
            if (System.Text.RegularExpressions.Regex.IsMatch(s, @"password|passwd|token|secret|api[_-]?key|private key|authorization", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "CREDENTIAL";
            if (System.Text.RegularExpressions.Regex.IsMatch(s, @"CreateRemoteThread|VirtualAlloc|WinExec|cmd\.exe|powershell|/bin/(sh|bash)|system\s*\(", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "EXECUTION";
            if (System.Text.RegularExpressions.Regex.IsMatch(s, @"\.dll\b|\.so(\.|$)|LoadLibrary|dlopen", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "LIBRARY";
            return "TEXT";
        }
        private static void ScanStrings(AnalysisModel m, BinaryInput input)
        {
            var buffer = new byte[1024 * 1024];
            var sample = new byte[2048];
            long start = -1;
            int sampleLength = 0;
            for (long offset = 0; offset < input.Length;)
            {
                int count = input.Read(offset, buffer, buffer.Length);
                for (int i = 0; i < count; i++)
                {
                    byte value = buffer[i];
                    if (value >= 0x20 && value <= 0x7e)
                    {
                        if (start < 0) start = offset + i;
                        if (sampleLength < sample.Length) sample[sampleLength++] = value;
                    }
                    else if (start >= 0)
                    {
                        AddString(m, start, sample, sampleLength);
                        if (m.Strings.Count >= 50000) return;
                        start = -1;
                        sampleLength = 0;
                    }
                }
                offset += count;
            }
            if (start >= 0) AddString(m, start, sample, sampleLength);
        }

        private static void AddString(AnalysisModel m, long start, byte[] sample, int count)
        {
            if (count < 4) return;
            string text = Encoding.ASCII.GetString(sample, 0, count);
            SectionInfo section = m.Sections.Find(s => start >= s.Offset && start - s.Offset < s.FileSize)
                ?? m.Segments.Find(s => start >= s.Offset && start - s.Offset < s.FileSize);
            m.Strings.Add(new StringInfo
            {
                Offset = start,
                Address = section == null ? (ulong?)null : section.Address + (ulong)(start - section.Offset),
                Section = section == null ? "Unmapped" : section.Name,
                Value = text,
                Kind = Classify(text)
            });
        }

        private static void AddHeuristicFunctions(AnalysisModel m, BinaryInput input)
        {
            foreach (SectionInfo s in m.Sections)
            {
                if (m.Functions.Count >= 500) break;
                if (m.Architecture != "x86" && m.Architecture != "x86-64") break;
                if (!s.Executable || s.Offset < 0 || s.Offset >= input.Length) continue;
                long end = Math.Min(input.Length, s.Offset + Math.Min(s.FileSize, 8L * 1024L * 1024L));
                for (long p = s.Offset; p + 4 < end && m.Functions.Count < 500; p++)
                {
                    bool prolog = m.Architecture == "x86-64" && input[p] == 0x55 && input[p + 1] == 0x48 && input[p + 2] == 0x89 && input[p + 3] == 0xe5;
                    prolog = prolog || (m.Architecture == "x86" && input[p] == 0x55 && input[p + 1] == 0x8b && input[p + 2] == 0xec);
                    if (prolog && m.Functions.Count < 500) m.Functions.Add(new FunctionInfo { Name = "sub_" + (s.Address + (ulong)(p - s.Offset)).ToString("X"), Address = "0x" + (s.Address + (ulong)(p - s.Offset)).ToString("X"), Pseudocode = "// Candidate function boundary from a common prologue pattern.\r\n// Confirm with a full disassembler; this heuristic can miss or misidentify functions." });
                }
            }
            if (m.EntryPoint.HasValue)
            {
                string entry = "0x" + m.EntryPoint.Value.ToString("X"); bool exists = false;
                foreach (FunctionInfo f in m.Functions) if (f.Address == entry) exists = true;
                if (!exists) m.Functions.Insert(0, new FunctionInfo { Name = "entry_point", Address = entry });
            }
        }
        private static string H(byte[] b, int p, int n)
        {
            StringBuilder s = new StringBuilder(); for (int i = 0; i < n && p + i < b.Length; i++) { if (i > 0) s.Append(' '); s.Append(b[p + i].ToString("X2")); } return s.ToString();
        }
        private static void BuildPreview(AnalysisModel m, BinaryInput input)
        {
            m.Engine = "Built-in preview";
            m.EngineMessage = "The built-in instruction view decodes a small x86/x86-64 subset. Use Analyze (F5) for Ghidra disassembly and decompilation.";
            SectionInfo section = null; foreach (SectionInfo s in m.Sections) if (s.Executable) { section = s; break; }
            if (section == null && m.Sections.Count > 0) section = m.Sections[0];
            long start = section == null ? 0 : section.Offset, length = section == null ? Math.Min(1024, m.Size) : Math.Min(section.FileSize, 1024);
            if (start < 0 || start >= input.Length) return;
            var bytes = new byte[(int)length];
            int p = 0, end = input.Read(start, bytes, bytes.Length);
            while (p < end && m.Instructions.Count < 256)
            {
                int size = 1; string mnemonic = "db", operands = "0x" + bytes[p].ToString("X2");
                byte op = bytes[p]; ulong address = section == null ? (ulong)(start + p) : section.Address + (ulong)p;
                bool x86 = m.Architecture == "x86" || m.Architecture == "x86-64";
                if (!x86) { mnemonic = "db"; operands = "0x" + op.ToString("X2"); }
                else if (op == 0x90) { mnemonic = "nop"; operands = ""; }
                else if (op == 0xc3) { mnemonic = "ret"; operands = ""; }
                else if (op == 0xcc) { mnemonic = "int3"; operands = ""; }
                else if (op == 0x55) { mnemonic = "push"; operands = m.Architecture == "x86-64" ? "rbp" : "ebp"; }
                else if (op == 0x5d) { mnemonic = "pop"; operands = m.Architecture == "x86-64" ? "rbp" : "ebp"; }
                else if (op == 0xc9) { mnemonic = "leave"; operands = ""; }
                else if (op == 0x48 && p + 2 < end && bytes[p + 1] == 0x89 && bytes[p + 2] == 0xe5) { mnemonic = "mov"; operands = "rbp, rsp"; size = 3; }
                else if ((op == 0xe8 || op == 0xe9) && p + 4 < end)
                {
                    int rel = BitConverter.ToInt32(bytes, p + 1); size = 5; mnemonic = op == 0xe8 ? "call" : "jmp";
                    long target = unchecked((long)address + size + rel); operands = "0x" + unchecked((ulong)target).ToString("X");
                }
                else if ((op == 0xeb || op == 0x74 || op == 0x75) && p + 1 < end)
                {
                    int rel = (sbyte)bytes[p + 1]; size = 2; mnemonic = op == 0xeb ? "jmp" : op == 0x74 ? "je" : "jne";
                    long target = unchecked((long)address + size + rel); operands = "0x" + unchecked((ulong)target).ToString("X");
                }
                else if (op == 0xb8 && p + 4 < end) { mnemonic = "mov"; operands = "eax, 0x" + BitConverter.ToUInt32(bytes, p + 1).ToString("X"); size = 5; }
                m.Instructions.Add(new InstructionInfo { Address = "0x" + address.ToString("X"), Bytes = H(bytes, p, size), Mnemonic = mnemonic, Operands = operands, Function = "" }); p += size;
            }
        }
    }

    public sealed class GhidraReport
    {
        public bool Cached { get; set; }
        public bool FastDecompileLimited { get; set; }
        public bool RecoveredAnalysis { get; set; }
        public string Engine { get; set; }
        public List<FunctionInfo> Functions { get; set; }
        public List<InstructionInfo> Instructions { get; set; }
        public List<CallEdgeInfo> CallEdges { get; set; }
        public List<CrossReference> References { get; set; }
        public List<CodeBlockInfo> Blocks { get; set; }
        public bool ResultsLimited { get; set; }
        public List<MemorySymbol> MemorySymbols { get; set; }
    }

    public sealed partial class MainForm : Form
    {

        private AnalysisModel model;
        private readonly List<Panel> views = new List<Panel>();



        private Label fileTitle;
        private ToolStripStatusLabel status;
        private DataGridView programGrid;

        private DataGridView overviewGrid;
        private Button analyzeButton;
        private bool analysisRunning;
        private bool fileLoading;
        private string analysisFailure;
        private DataGridView sectionGrid, segmentGrid, stringGrid, importGrid, exportGrid, instructionGrid, edgeGrid;
        private ListBox functionList;
        private RichTextBox pseudocode;
        private TextBox notesBox;
        private FlowLayoutPanel indicatorsPanel;
        private static readonly string AppDirectory = Path.GetDirectoryName(typeof(MainForm).Assembly.Location);
        private static readonly string GhidraLauncher = Path.Combine(AppDirectory, ".engines", "ghidra_12.1.4_PUBLIC", "support", "analyzeHeadless.bat");
        private static readonly string JavaHome = Path.Combine(AppDirectory, ".engines", "jdk-21.0.13+9");
        private static readonly string GhidraScript = Path.Combine(AppDirectory, "ghidra", "ExportAnalysis.java");
        private readonly string appData = AtlasTheme.PreferencesDirectory;

        public MainForm()
        {
            Text = "Binary Atlas";
            Icon = Branding.AppIcon;
            MinimumSize = new Size(980, 660); Size = new Size(1320, 840); StartPosition = FormStartPosition.CenterScreen;
            BackColor = Background; ForeColor = TextColor; Font = new Font("Segoe UI", 9F); KeyPreview = true;
            BuildUi();
            UpdateAnalysisButton();

        }

        private Button MakeButton(string label, Color back, Color fore, Action action)
        {
            var button = new Button { Text = label, AutoSize = true, Height = 34, FlatStyle = FlatStyle.Flat,
                BackColor = back, ForeColor = fore, UseVisualStyleBackColor = false, Cursor = Cursors.Hand,
                Font = new Font("Segoe UI Semibold", 9F), Margin = new Padding(4, 4, 0, 3), Padding = new Padding(9, 0, 9, 0) };
            bool primary = back == Mint;
            button.Tag = primary;
            StyleActionButton(button, primary);
            button.Click += delegate { action(); };
            return button;
        }

        private void StyleActionButton(Button button, bool primary)
        {
            button.BackColor = primary ? Mint : PanelLight;
            button.ForeColor = primary ? AccentText : TextColor;
            button.FlatAppearance.BorderSize = primary ? 0 : 1;
            button.FlatAppearance.BorderColor = Line;
            button.FlatAppearance.MouseOverBackColor = theme.Colors[primary ? 14 : 13];
        }
        private Panel Page(string title)
        {
            return new Panel { Text = title, Dock = DockStyle.Fill, BackColor = Background, ForeColor = TextColor };
        }
        private Panel CreateOverview()
        {
            var page = Page("Program");
            programGrid = MakeGrid();
            overviewGrid = MakeGrid();
            var split = new SplitContainer { Dock = DockStyle.Fill, Size = new Size(250, 520),
                Orientation = Orientation.Horizontal, SplitterDistance = 260, SplitterWidth = 5, BackColor = Line };
            split.Panel1.Controls.Add(ViewPane("Properties", programGrid));
            split.Panel2.Controls.Add(ViewPane("Sections", overviewGrid));
            page.Controls.Add(split);
            return page;
        }

        private Panel CreateDisassembly()
        {
            Panel page = Page("Disassembly");
            instructionGrid = MakeGrid();
            AddGridView(page, instructionGrid, "Double-click an instruction to follow its references.");
            return page;
        }
        private Panel CreateFunctions()
        {
            functionList = new ListBox { Dock = DockStyle.Fill, BackColor = SurfaceColor, ForeColor = TextColor,
                BorderStyle = BorderStyle.None, Font = new Font("Consolas", 9), IntegralHeight = false,
                HorizontalScrollbar = true };
            functionList.SelectedIndexChanged += FunctionSelected;
            pseudocode = Editor(true);
            pseudocode.BackColor = theme.Colors[11];
            pseudocode.ForeColor = theme.Colors[12];
            var page = Page("Decompiler");
            page.Controls.Add(pseudocode);
            return page;
        }

        private Panel CreateStrings()
        {
            Panel page = Page("Strings");
            stringGrid = MakeGrid();
            AddGridView(page, stringGrid, "Double-click a string to inspect its references or file bytes.");
            return page;
        }
        private Panel CreateSections()
        {
            Panel page = Page("Sections & segments"); TableLayoutPanel layout = new TableLayoutPanel(); layout.Dock = DockStyle.Fill; layout.ColumnCount = 1; layout.RowCount = 2; layout.RowStyles.Add(new RowStyle(SizeType.Percent, 60)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
            sectionGrid = MakeGrid(); segmentGrid = MakeGrid();
            layout.Controls.Add(ViewPane("Sections", sectionGrid), 0, 0);
            layout.Controls.Add(ViewPane("Segments", segmentGrid), 0, 1);
            page.Controls.Add(layout);
            return page;
        }
        private Panel CreateImports()
        {
            Panel page = Page("Imports & exports"); TableLayoutPanel layout = new TableLayoutPanel(); layout.Dock = DockStyle.Fill; layout.ColumnCount = 1; layout.RowCount = 2; layout.RowStyles.Add(new RowStyle(SizeType.Percent, 72)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 28));
            importGrid = MakeGrid(); exportGrid = MakeGrid();
            layout.Controls.Add(ViewPane("Imported symbols", importGrid), 0, 0);
            layout.Controls.Add(ViewPane("Exported symbols", exportGrid), 0, 1);
            page.Controls.Add(layout);
            return page;
        }
        private Panel CreateCallGraph()
        {
            Panel page = Page("Call graph"); edgeGrid = MakeGrid(); return BuildCallGraphPage(page);
        }
        private Panel CreateIndicators()
        {
            Panel page = Page("Indicators"); indicatorsPanel = new FlowLayoutPanel(); indicatorsPanel.Dock = DockStyle.Fill; indicatorsPanel.AutoScroll = true; indicatorsPanel.FlowDirection = FlowDirection.TopDown; indicatorsPanel.WrapContents = false; page.Controls.Add(indicatorsPanel); return page;
        }
        private Panel CreateNotes()
        {
            Panel page = Page("Notes & bookmarks"); TableLayoutPanel layout = new TableLayoutPanel(); layout.Dock = DockStyle.Fill; layout.ColumnCount = 1; layout.RowCount = 3; layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
            Label title = new Label(); title.Text = "Analyst notes (saved in your local profile)"; title.Dock = DockStyle.Fill; title.ForeColor = Muted; title.TextAlign = ContentAlignment.MiddleLeft;
            notesBox = new TextBox(); notesBox.Dock = DockStyle.Fill; notesBox.Multiline = true; notesBox.ScrollBars = ScrollBars.Vertical; notesBox.BackColor = SurfaceColor; notesBox.ForeColor = TextColor; notesBox.BorderStyle = BorderStyle.FixedSingle; notesBox.Font = new Font("Segoe UI", 10F);
            FlowLayoutPanel bottom = new FlowLayoutPanel(); bottom.Dock = DockStyle.Fill; bottom.FlowDirection = FlowDirection.LeftToRight; bottom.Padding = new Padding(0, 6, 0, 0);
            bottom.Controls.Add(MakeButton("Save notes", PanelLight, TextColor, SaveNotes)); bottom.Controls.Add(MakeButton("Bookmark selected address", PanelLight, TextColor, AddBookmark)); bottom.Controls.Add(MakeButton("Open bookmarks", PanelLight, TextColor, ShowBookmarks));
            layout.Controls.Add(title, 0, 0); layout.Controls.Add(notesBox, 0, 1); layout.Controls.Add(bottom, 0, 2); page.Controls.Add(layout); return page;
        }

        private DataGridView MakeGrid()
        {
            DataGridView g = new DataGridView(); g.Dock = DockStyle.Fill; g.BackgroundColor = SurfaceColor; g.BorderStyle = BorderStyle.None; g.GridColor = Line; g.EnableHeadersVisualStyles = false;
            g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal; g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None; g.RowTemplate.Height = 20;
            g.ColumnHeadersDefaultCellStyle.BackColor = PanelLight; g.ColumnHeadersDefaultCellStyle.ForeColor = TextColor; g.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9F); g.ColumnHeadersHeight = 25;
            g.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 0, 3, 0);
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = PanelLight;
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            g.DefaultCellStyle.Font = new Font("Consolas", 9F);
            g.DefaultCellStyle.Padding = new Padding(4, 0, 3, 0);
            g.AllowUserToResizeRows = false;
            g.MultiSelect = false;
            g.RowHeadersVisible = false; g.AllowUserToAddRows = false; g.AllowUserToDeleteRows = false; g.ReadOnly = true; g.SelectionMode = DataGridViewSelectionMode.FullRowSelect; g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            StyleGrid(g);
            return g;
        }
        private void StyleGrid(DataGridView grid)
        {
            grid.BackgroundColor = SurfaceColor;
            grid.GridColor = Line;
            grid.ColumnHeadersDefaultCellStyle.BackColor = PanelLight;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = TextColor;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = PanelLight;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = TextColor;
            grid.DefaultCellStyle.BackColor = SurfaceColor;
            grid.DefaultCellStyle.ForeColor = TextColor;
            grid.DefaultCellStyle.SelectionBackColor = theme.Colors[9];
            grid.DefaultCellStyle.SelectionForeColor = theme.Colors[15];
            grid.AlternatingRowsDefaultCellStyle.BackColor = theme.Colors[10];
            if (grid == instructionGrid)
            {
                foreach (string name in new[] { "Bytes", "Mnemonic", "Operands", "Comment" })
                {
                    var column = grid.Columns[name];
                    if (column == null) continue;
                    column.DefaultCellStyle.ForeColor = name == "Mnemonic" ? Mint : name == "Operands" ? theme.Colors[12] : Muted;
                }
            }
        }
        private static DataTable Table(string[] columns)
        {
            DataTable t = new DataTable(); foreach (string c in columns) t.Columns.Add(c); return t;
        }

        private void OpenBinary()
        {
            if (fileLoading) return;
            if (analysisRunning) { SetStatus("Wait for Ghidra to finish before opening another file."); return; }
            using (var dialog = new OpenFileDialog { Title = "Open binary for static analysis", Filter = "All files (*.*)|*.*", CheckFileExists = true })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) OpenBinaryFile(dialog.FileName);
            }
        }

        private async void OpenBinaryFile(string path)
        {
            fileLoading = true;
            UpdateAnalysisButton();
            SetStatus("Reading " + Path.GetFileName(path) + "…");
            AnalysisModel loaded;
            try
            {
                loaded = await System.Threading.Tasks.Task.Run(() => BinaryAnalyzer.Load(path));
                if (IsDisposed) return;
                model = loaded;
                ResetWorkspace();
                LoadNotes();
                RefreshViews();
                SetStatus("Loaded " + model.Name + " · static inspection only");
                SelectTab(2);
                SelectTab(1);
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                SetStatus("Could not open " + Path.GetFileName(path));
                MessageBox.Show(this, ex.Message, "Unable to open file", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            finally
            {
                fileLoading = false;
                if (!IsDisposed) UpdateAnalysisButton();
            }
            if (loaded.Format == "PE" || loaded.Format == "ELF" || loaded.Format == "Mach-O")
                StartGhidra(false);
        }

        private void RefreshViews()
        {
            if (model == null) return;
            fileTitle.Text = model.Name + "   ·   " + model.Format + " / " + model.Architecture;
            var properties = Table(new[] { "Property", "Value" });
            properties.Rows.Add("Name", model.Name);
            properties.Rows.Add("Format", model.FormatDetail);
            properties.Rows.Add("Architecture", model.Architecture);
            properties.Rows.Add("Size", FormatSize(model.Size));
            properties.Rows.Add("Entry", model.EntryPoint.HasValue ? Hex(model.EntryPoint.Value) : "Unknown");
            properties.Rows.Add("Engine", model.Engine);
            properties.Rows.Add("Analysis details", model.EngineMessage);
            properties.Rows.Add("Functions", model.Functions.Count.ToString());
            properties.Rows.Add("Strings", model.Strings.Count.ToString());
            properties.Rows.Add("Imports", model.Imports.Count.ToString());
            properties.Rows.Add("SHA-256", model.Hash);
            programGrid.DataSource = properties;
            SetColumnWidth(programGrid, "Value", 190);
            DataTable sections = Table(new string[] { "Name", "Address", "File offset", "File size", "Memory size", "R/W/X", "Kind" });
            foreach (SectionInfo s in model.Sections) sections.Rows.Add(s.Name, Hex(s.Address), Hex((ulong)Math.Max(0, s.Offset)), FormatSize(s.FileSize), FormatSize(s.VirtualSize), s.Permissions, s.Kind);
            DataTable segments = Table(new string[] { "Segment", "Address", "File offset", "File size", "Memory size", "R/W/X" });
            foreach (SectionInfo s in model.Segments) segments.Rows.Add(s.Name, Hex(s.Address), Hex((ulong)Math.Max(0, s.Offset)), FormatSize(s.FileSize), FormatSize(s.VirtualSize), s.Permissions);
            if (sectionGrid != null) sectionGrid.DataSource = sections;
            if (segmentGrid != null) segmentGrid.DataSource = segments;
            overviewGrid.DataSource = sections;
            DataTable strings = Table(new string[] { "File offset", "Virtual address", "Class", "Section", "String" });
            foreach (StringInfo s in model.Strings) strings.Rows.Add(Hex((ulong)s.Offset), s.Address.HasValue ? Hex(s.Address.Value) : "—", s.Kind, s.Section, s.Value);
            stringGrid.DataSource = strings;
            SetColumnWidth(stringGrid, "String", 280);
            SetColumnWidth(stringGrid, "Class", 64);
            DataTable imports = Table(new string[] { "Library", "Imported symbol" }); foreach (ImportInfo i in model.Imports) imports.Rows.Add(i.Library, i.Symbol); importGrid.DataSource = imports;
            DataTable exports = Table(new string[] { "Exported symbol" }); foreach (string e in model.Exports) exports.Rows.Add(e); exportGrid.DataSource = exports;
            DataTable instructions = Table(new[] { "Address", "Bytes", "Mnemonic", "Operands", "Function", "Comment" });
            foreach (InstructionInfo i in model.Instructions)
                instructions.Rows.Add(i.Address, i.Bytes, i.Mnemonic, i.Operands, DisplayName(i.FunctionAddress, i.Function), CommentAt(i.Address));
            bool wasSyncing = syncing;
            syncing = true;
            try { instructionGrid.DataSource = instructions; }
            finally { syncing = wasSyncing; }
            SetColumnWidth(instructionGrid, "Operands", 160);
            SetColumnWidth(instructionGrid, "Mnemonic", 67);
            SetColumnWidth(instructionGrid, "Bytes", 88);
            StyleGrid(instructionGrid);
            DataTable edges = Table(new string[] { "Caller", "Callee", "Call site" }); foreach (CallEdgeInfo e in model.CallEdges) edges.Rows.Add(DisplayName(e.CallerAddress, e.Caller), DisplayName(e.CalleeAddress, e.Callee), e.Address); edgeGrid.DataSource = edges;

            RefreshWorkspaceViews();
            BuildIndicators();
        }

        private void BuildIndicators()
        {
            indicatorsPanel.Controls.Clear();
            AddIndicator("Format and architecture", model.Format + " · " + model.Architecture, "INFO");
            string[] kinds = { "NETWORK", "CREDENTIAL", "EXECUTION", "LIBRARY" };
            foreach (string kind in kinds)
            {
                List<StringInfo> matches = new List<StringInfo>(); foreach (StringInfo s in model.Strings) if (s.Kind == kind) matches.Add(s);
                StringBuilder body = new StringBuilder(); foreach (StringInfo s in matches) { if (body.Length > 0) body.AppendLine(); body.Append(Hex((ulong)s.Offset)).Append("  ").Append(s.Value); }
                AddIndicator(kind + " string matches", matches.Count == 0 ? "No matching printable strings found." : body.ToString(), matches.Count == 0 ? "CLEAR" : "REVIEW");
            }
            AddIndicator("Interpretation", "These are string-pattern matches only. They do not prove behavior, malware, vulnerability, or exploitability.", "LIMIT");
        }
        private void AddIndicator(string title, string body, string badge)
        {
            Panel card = new Panel(); card.Width = Math.Max(500, indicatorsPanel.ClientSize.Width - 28); card.Height = 90; card.BackColor = SurfaceColor; card.Margin = new Padding(0, 0, 0, 8); card.Padding = new Padding(14);
            Label head = new Label(); head.Text = title + "    ·    " + badge; head.Font = new Font("Segoe UI", 10F, FontStyle.Bold); head.ForeColor = Mint; head.Dock = DockStyle.Top; head.Height = 23;
            Label text = new Label(); text.Text = body; text.Font = new Font("Consolas", 9F); text.ForeColor = Muted; text.Dock = DockStyle.Fill; text.AutoEllipsis = true;
            card.Controls.Add(text); card.Controls.Add(head); indicatorsPanel.Controls.Add(card);
        }
        private void FunctionSelected(object sender, EventArgs e)
        {
            if (functionList.SelectedIndex < 0 || model == null) return;
            ShowSelectedFunction();
        }

        private void UpdateAnalysisButton()
        {
            analyzeButton.Enabled = !analysisRunning && !fileLoading && model != null;
        }

        private static string GhidraSetupIssue()
        {
            if (!File.Exists(GhidraLauncher)) return "Bundled Ghidra 12.1.4 is missing. Keep the .engines folder beside BinaryAtlas.exe.";
            if (!File.Exists(Path.Combine(JavaHome, "bin", "java.exe")) || !File.Exists(Path.Combine(JavaHome, "bin", "javac.exe")))
                return "Bundled Temurin JDK 21.0.13+9 is missing or incomplete. Keep the .engines folder beside BinaryAtlas.exe.";
            if (!File.Exists(GhidraScript)) return "The Ghidra bridge is missing. Keep the ghidra folder beside BinaryAtlas.exe.";
            return null;
        }

        private void RunGhidra() { StartGhidra(true); }
        private void RunFullGhidra() { StartGhidra(true, true); }

        private void StartGhidra(bool manual, bool full = false)
        {
            if (analysisRunning || fileLoading) return;
            if (model == null) { MessageBox.Show(this, "Open a binary first.", "No binary", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (String.IsNullOrEmpty(model.Path)) { SetStatus("Locate the original binary before running Ghidra."); return; }
            string issue = GhidraSetupIssue();
            if (issue != null)
            {
                SetStatus(issue);
                SyncWorkbenchCompanions();
                if (manual) MessageBox.Show(this, issue, "Ghidra setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            workspaceEdits.Declarations = typeBox.Text;
            AnalyzeInBackground(GhidraScript, model, !full && model.Size >= 64L * 1024 * 1024, !manual);
        }

        private async void AnalyzeInBackground(string script, AnalysisModel current, bool fast, bool allowCache)
        {
            analysisRunning = true;
            analysisFailure = null;
            UpdateAnalysisButton();
            SyncWorkbenchCompanions();
            SetStatus("Running Ghidra analysis…");
            try
            {
                var progress = new Progress<string>(message => { if (!IsDisposed && analysisRunning) SetStatus(message); });
                GhidraReport result = await System.Threading.Tasks.Task.Run(() => AnalyzeWithGhidra(script, current, workspaceEdits, progress, fast, allowCache));
                if (IsDisposed) return;
                current.Functions = result.Functions;
                current.Instructions = result.Instructions;
                current.CallEdges = result.CallEdges;
                current.References = result.References;
                current.Blocks = result.Blocks;
                current.ResultsLimited = result.ResultsLimited;
                current.MemorySymbols = result.MemorySymbols ?? new List<MemorySymbol>();
                current.Engine = "Ghidra";
                current.EngineMessage = (result.Cached ? "Loaded saved Ghidra analysis. " : "")
                    + (result.RecoveredAnalysis ? "Ghidra recovery pass. The Stack analyzer was skipped." : "Analysis supplied by Ghidra.")
                    + (result.FastDecompileLimited ? " Fast pseudocode preview. Choose Analysis → Full Ghidra analysis for wider coverage." : "");
                memoryModel = null;
                analysisRevision = new object();
                ResetAnalyst();
                RefreshViews();
                var selected = CurrentFunction();
                if (visibleView == 1 || visibleView == 2)
                {
                    var first = current.Functions.Find(f => !String.IsNullOrWhiteSpace(f.Pseudocode));
                    if (first != null && (selected == null || (current.EntryPoint.HasValue && Key(currentAddress) == Key(Hex(current.EntryPoint.Value))
                        && String.IsNullOrWhiteSpace(selected.Pseudocode))))
                        Jump(first.Address, null, visibleView);
                    SyncWorkbenchCompanions();
                }
                SetStatus((result.Cached ? "Restored cached Ghidra analysis" : "Ghidra analysis complete") + " · " + current.Functions.Count + " functions"
                    + (result.RecoveredAnalysis ? " · recovery pass, stack analysis skipped" : "")
                    + (result.FastDecompileLimited ? " · fast pseudocode preview" : "")
                    + (result.ResultsLimited ? " · export limits reached" : ""));
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                analysisFailure = "Ghidra analysis failed. Press F5 to retry. The error dialog contains details.";
                analysisRunning = false;
                SyncWorkbenchCompanions();
                SetStatus("Ghidra analysis failed");
                MessageBox.Show(this, ex.Message, "Ghidra analysis failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                analysisRunning = false;
                if (!IsDisposed) UpdateAnalysisButton();
            }
        }

        private static void StageInput(AnalysisModel model, string destination)
        {
            using (var source = new FileStream(model.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = SHA256.Create())
            {
                if (source.Length != model.Size)
                    throw new IOException("The file changed after it was opened. Reopen it before running Ghidra.");

                using (var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write))
                {
                    var buffer = new byte[1024 * 1024];
                    int count;
                    while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        sha.TransformBlock(buffer, 0, count, buffer, 0);
                        target.Write(buffer, 0, count);
                    }
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                if (BinaryAnalyzer.HexDigest(sha.Hash) != model.Hash)
                    throw new IOException("The file changed after it was opened. Reopen it before running Ghidra.");
            }
        }

        private sealed class GhidraRunFailure : Exception
        {
            internal readonly bool RetryWithRecovery;
            internal GhidraRunFailure(string message, bool retryWithRecovery) : base(message) { RetryWithRecovery = retryWithRecovery; }
        }

        private static GhidraReport AnalyzeWithGhidra(string script, AnalysisModel model, WorkspaceEdits edits, IProgress<string> progress,
            bool fast, bool allowCache)
        {
            string workRoot = Path.Combine(AppDirectory, "AnalysisSessions");
            string work = Path.Combine(workRoot, Guid.NewGuid().ToString("N"));
            string input = Path.Combine(work, "input.bin");
            string types = Path.Combine(work, "types.h");
            string changes = Path.Combine(work, "edits.tsv");
            try
            {
                Directory.CreateDirectory(work);
                edits.WriteBridgeInput(types, changes);
                string bridge = Path.Combine(work, "ExportAnalysis.java");
                File.Copy(script, bridge);
                string cachePath = Path.Combine(workRoot, fast ? "last-fast-report.cache" : "last-full-report.cache");
                string cacheKey = ReportCacheKey(model.Hash, bridge, types, changes);
                var cached = allowCache ? TryReadReportCache(cachePath, cacheKey) : null;
                if (cached != null) return cached;
                StageInput(model, input);
                try { return RunGhidraPass(work, input, types, changes, false, fast, cachePath, cacheKey, progress); }
                catch (GhidraRunFailure failure)
                {
                    if (!failure.RetryWithRecovery) throw;
                    if (progress != null) progress.Report("Ghidra hit a database or stack error. Retrying with stack analysis disabled…");
                    try { return RunGhidraPass(work, input, types, changes, true, fast, cachePath, cacheKey, progress); }
                    catch (GhidraRunFailure retry)
                    {
                        throw new InvalidOperationException("Ghidra failed in both standard and recovery analysis.\r\n\r\n" + failure.Message + "\r\n\r\n" + retry.Message);
                    }
                }
            }
            finally
            {
                try
                {
                    if (String.Equals(Path.GetDirectoryName(work), workRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists(work))
                        Directory.Delete(work, true);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static GhidraReport RunGhidraPass(string work, string input, string types, string changes, bool recovery, bool fast,
            string cachePath, string cacheKey, IProgress<string> progress)
        {
            string pass = recovery ? "recovery" : "standard";
            string project = Path.Combine(work, pass);
            string report = Path.Combine(work, pass + ".json");
            string log = work + "-" + pass + ".log";
            Directory.CreateDirectory(project);
            string command = CmdQuote(GhidraLauncher) + " " + CmdQuote(project) + " BinaryAtlas"
                + " -import " + CmdQuote(input) + " -scriptPath " + CmdQuote(work)
                + (recovery ? " -preScript ExportAnalysis.java recover" : "")
                + " -postScript ExportAnalysis.java " + CmdQuote(report) + " " + CmdQuote(types) + " " + CmdQuote(changes)
                + (fast ? " fast" : " full")
                + " -log " + CmdQuote(log) + " -deleteProject";
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /s /v:off /c \"" + command + "\"")
            {
                WorkingDirectory = Path.GetDirectoryName(GhidraLauncher),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            info.EnvironmentVariables["XDG_CONFIG_HOME"] = work;
            info.EnvironmentVariables["XDG_CACHE_HOME"] = work;
            foreach (string setting in new[] { "GHIDRA_MAXMEM", "GHIDRA_HEADLESS_MAXMEM",
                "GHIDRA_JAVA_OPTIONS", "GHIDRA_HEADLESS_JAVA_OPTIONS", "JAVA_TOOL_OPTIONS",
                "_JAVA_OPTIONS", "JDK_JAVA_OPTIONS" })
                info.EnvironmentVariables.Remove(setting);
            info.EnvironmentVariables["JAVA_HOME"] = JavaHome;
            if (recovery) info.EnvironmentVariables["GHIDRA_HEADLESS_JAVA_OPTIONS"] = "-Xss4m";
            info.EnvironmentVariables.Remove("OPENAI_API_KEY");
            info.EnvironmentVariables["PATH"] = Path.Combine(JavaHome, "bin") + ";" + info.EnvironmentVariables["PATH"];
            var output = new StringBuilder();
            var recent = new StringBuilder();
            bool recoveryCandidate = false;
            using (var worker = new Process { StartInfo = info })
            {
                DataReceivedEventHandler capture = delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    const string marker = "Binary Atlas phase: ";
                    int phase = e.Data.IndexOf(marker, StringComparison.Ordinal);
                    if (phase >= 0 && progress != null) progress.Report(e.Data.Substring(phase + marker.Length).Trim());
                    lock (output)
                    {
                        if (output.Length < 10000) output.AppendLine(e.Data);
                        recent.AppendLine(e.Data);
                        if (recent.Length > 8000) recent.Remove(0, recent.Length - 8000);
                        recoveryCandidate |= IsGhidraRecoveryError(e.Data);
                    }
                };
                worker.OutputDataReceived += capture;
                worker.ErrorDataReceived += capture;
                worker.Start();
                worker.StandardInput.Close();
                worker.BeginOutputReadLine();
                worker.BeginErrorReadLine();
                worker.WaitForExit();
                if (worker.ExitCode != 0 || !File.Exists(report) || recoveryCandidate)
                {
                    string detail = recoveryCandidate ? "Ghidra reported a database buffer or Java stack error." : "Ghidra did not produce an analysis report.";
                    if (!File.Exists(log)) File.WriteAllText(log, output.ToString() + Environment.NewLine + recent, Encoding.UTF8);
                    throw new GhidraRunFailure(detail + "\r\n\r\nDiagnostic log: " + log, recoveryCandidate);
                }
            }
            var result = ReadGhidraReport(File.ReadAllText(report, Encoding.UTF8));
            result.RecoveredAnalysis = recovery;
            if (!recovery) TrySaveReportCache(cachePath, cacheKey, report, work);
            try { File.Delete(log); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return result;
        }

        private static GhidraReport ReadGhidraReport(string json)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
            var result = serializer.Deserialize<GhidraReport>(json);
            if (result == null || result.Functions == null || result.Instructions == null || result.CallEdges == null || result.References == null || result.Blocks == null)
                throw new InvalidDataException("Ghidra returned an incomplete analysis report.");
            return result;
        }

        private static string ReportCacheKey(string binaryHash, params string[] inputs)
        {
            var key = new StringBuilder("ghidra-12.1.4/report-1/").Append(binaryHash);
            using (var sha = SHA256.Create())
                foreach (string input in inputs)
                    using (var stream = File.OpenRead(input)) key.Append('/').Append(BinaryAnalyzer.HexDigest(sha.ComputeHash(stream)));
            return key.ToString();
        }

        private static GhidraReport TryReadReportCache(string path, string key)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    if (reader.ReadLine() != key) return null;
                    var result = ReadGhidraReport(reader.ReadToEnd());
                    result.Cached = true;
                    return result;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private static void TrySaveReportCache(string path, string key, string report, string work)
        {
            try
            {
                string staged = Path.Combine(work, "report.cache");
                using (var output = File.Create(staged))
                using (var input = File.OpenRead(report))
                {
                    byte[] header = Encoding.UTF8.GetBytes(key + "\n");
                    output.Write(header, 0, header.Length);
                    input.CopyTo(output);
                }
                if (File.Exists(path)) File.Replace(staged, path, null);
                else File.Move(staged, path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static bool IsGhidraRecoveryError(string line)
        {
            return line.IndexOf("Locked buffer:", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("checkpoint with locked buffers", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("java.lang.StackOverflowError", StringComparison.Ordinal) >= 0;
        }

        private void SaveNotes()
        {
            if (model == null) { SetStatus("Open a binary before saving notes"); return; }
            try { if (projectPath != null) { SetStatus("Use Save project to keep these notes."); return; } string path = AnnotationPath(); Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, notesBox.Text, Encoding.UTF8); SetStatus("Notes saved locally for this file"); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save notes", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
        private void LoadNotes()
        {
            if (notesBox == null || model == null) return;
            try { string path = AnnotationPath(); notesBox.Text = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : ""; } catch { notesBox.Text = ""; }
        }
        private string AnnotationPath() { return Path.Combine(appData, "annotations", model.Hash + ".txt"); }
        private string BookmarkPath() { return Path.Combine(appData, "annotations", model.Hash + ".bookmarks"); }
        private void AddBookmark()
        {
            if (model == null) { SetStatus("Open a binary before adding a bookmark"); return; }
            string address = visibleView == 9 && currentOffset.HasValue ? "file:" + Hex((ulong)currentOffset.Value) : currentAddress;
            if (String.IsNullOrEmpty(address) && currentOffset.HasValue) address = "file:" + Hex((ulong)currentOffset.Value);
            if (String.IsNullOrEmpty(address)) { SetStatus("Select an address or file offset first."); return; }
            if (workspaceEdits.Bookmarks.Contains(address)) { SetStatus("This location is already bookmarked."); return; }
            workspaceEdits.Bookmarks.Add(address);
            if (projectPath != null) { SetStatus("Bookmark added at " + address); return; }
            try
            {
                string path = BookmarkPath();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.AppendAllText(path, address + Environment.NewLine, Encoding.UTF8);
                SetStatus("Bookmark added at " + address);
            }
            catch (Exception ex) { SetStatus("Bookmark added to workspace. Save the project to keep it. " + ex.Message); }
        }
        private void ShowBookmarks()
        {
            if (model == null) { SetStatus("Open a binary before viewing bookmarks"); return; }
            ShowBookmarkList();
        }

        private void ExportReport()
        {
            if (model == null) { MessageBox.Show(this, "Open a binary before exporting a report.", "No binary", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Filter = "JSON report (*.json)|*.json"; d.FileName = model.Name + ".analysis.json"; if (d.ShowDialog(this) != DialogResult.OK) return;
                Dictionary<string, object> report = new Dictionary<string, object>();
                report["GeneratedAt"] = DateTime.UtcNow.ToString("o"); report["FileName"] = model.Name; report["Size"] = model.Size; report["SHA256"] = model.Hash; report["Format"] = model.FormatDetail; report["Architecture"] = model.Architecture; report["Endianness"] = model.Endianness; report["EntryPoint"] = model.EntryPoint.HasValue ? Hex(model.EntryPoint.Value) : null; report["Engine"] = model.Engine;
                report["Sections"] = model.Sections; report["Segments"] = model.Segments; report["Strings"] = model.Strings; report["Imports"] = model.Imports; report["Exports"] = model.Exports; report["Functions"] = model.Functions; report["Instructions"] = model.Instructions; report["CallEdges"] = model.CallEdges; report["Notes"] = notesBox == null ? "" : notesBox.Text;
                report["References"] = model.References; report["Blocks"] = model.Blocks; report["ResultsLimited"] = model.ResultsLimited;
                report["Limitations"] = new string[] { "Container parsing is best-effort.", "The built-in instruction preview decodes a small x86/x86-64 subset.", "Heuristic function candidates and string indicators are not verified findings.", "The app did not execute or modify the input file." };
                try { JavaScriptSerializer serializer = new JavaScriptSerializer(); serializer.MaxJsonLength = Int32.MaxValue; File.WriteAllText(d.FileName, serializer.Serialize(report), Encoding.UTF8); SetStatus("Report exported"); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Report export failed", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        }
        private void SetStatus(string message)
        {
            if (status != null) status.Text = message;
        }
        private static string CmdQuote(string value)
        {
            if (value.IndexOfAny(new[] { '"', '%', '!', '^', '\r', '\n' }) >= 0)
                throw new InvalidOperationException("Move the Ghidra installation or temporary folder to a path without command expansion characters.");
            return "\"" + value + "\"";
        }
        private static string Hex(ulong v) { return "0x" + v.ToString("X"); }
        private static string FormatSize(long value)
        {
            if (value >= 1024L * 1024 * 1024) return (value / (1024.0 * 1024 * 1024)).ToString("0.##") + " GiB";
            if (value < 1024) return value + " B"; if (value < 1024 * 1024) return (value / 1024.0).ToString("0.#") + " KB"; return (value / (1024.0 * 1024.0)).ToString("0.##") + " MB";
        }
    }

    internal static class Branding
    {
        internal static readonly Bitmap Logo = LoadLogo();
        internal static readonly Icon AppIcon = LoadIcon();

        private static Bitmap LoadLogo()
        {
            using (Stream stream = typeof(Branding).Assembly.GetManifestResourceStream("BinaryAtlas.Logo"))
            using (var logo = new Bitmap(stream))
                return new Bitmap(logo);
        }

        private static Icon LoadIcon()
        {
            using (Stream stream = typeof(Branding).Assembly.GetManifestResourceStream("BinaryAtlas.Icon"))
            using (var icon = new Icon(stream, SystemInformation.IconSize))
                return (Icon)icon.Clone();
        }
    }

    internal sealed class StartupContext : ApplicationContext
    {
        private readonly Timer timer;

        internal StartupContext()
        {
            var theme = AtlasTheme.Load();
            var splash = new Form
            {
                Text = "Binary Atlas",
                Icon = Branding.AppIcon,
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.CenterScreen,
                ShowInTaskbar = false,
                BackColor = theme.Colors[0],
                ClientSize = new Size(330, 245)
            };
            var logo = new PictureBox
            {
                Image = Branding.Logo,
                SizeMode = PictureBoxSizeMode.Zoom,
                Dock = DockStyle.Fill,
                Padding = new Padding(0, 22, 0, 4),
                AccessibleName = "Binary Atlas logo"
            };
            var name = new Label
            {
                Text = "Binary Atlas",
                Font = new Font("Segoe UI Semibold", 19F),
                ForeColor = theme.Colors[4],
                Dock = DockStyle.Bottom,
                Height = 58,
                TextAlign = ContentAlignment.TopCenter
            };
            splash.Controls.Add(logo);
            splash.Controls.Add(name);
            splash.Paint += delegate(object sender, PaintEventArgs args)
            {
                using (var border = new Pen(theme.Colors[3]))
                    args.Graphics.DrawRectangle(border, 0, 0, splash.ClientSize.Width - 1, splash.ClientSize.Height - 1);
            };

            MainForm = splash;
            timer = new Timer { Interval = 650 };
            timer.Tick += delegate
            {
                timer.Stop();
                var window = new MainForm();
                MainForm = window;
                window.Show();
                splash.Close();
            };
            splash.Show();
            timer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var startup = new StartupContext())
                Application.Run(startup);
        }
    }
}
