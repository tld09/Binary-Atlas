// Binary Atlas Ghidra bridge. Run with analyzeHeadless -postScript ExportAnalysis.java <json-path>.
import java.io.FileOutputStream;
import java.io.OutputStreamWriter;
import java.io.Writer;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Base64;
import java.util.Comparator;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

import ghidra.app.decompiler.DecompInterface;
import ghidra.app.decompiler.DecompileResults;
import ghidra.app.decompiler.ClangLine;
import ghidra.app.decompiler.ClangToken;
import ghidra.app.decompiler.component.DecompilerUtils;
import ghidra.app.cmd.function.ApplyFunctionSignatureCmd;
import ghidra.app.util.cparser.C.CParser;
import ghidra.app.util.parser.FunctionSignatureParser;
import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.Address;
import ghidra.program.model.block.BasicBlockModel;
import ghidra.program.model.block.CodeBlock;
import ghidra.program.model.block.CodeBlockIterator;
import ghidra.program.model.block.CodeBlockReference;
import ghidra.program.model.block.CodeBlockReferenceIterator;
import ghidra.program.database.mem.AddressSourceInfo;
import ghidra.program.model.listing.Function;
import ghidra.program.model.listing.FunctionIterator;
import ghidra.program.model.listing.FunctionManager;
import ghidra.program.model.listing.Instruction;
import ghidra.program.model.listing.InstructionIterator;
import ghidra.program.model.listing.Listing;
import ghidra.program.model.symbol.Reference;
import ghidra.program.model.symbol.Symbol;
import ghidra.program.model.symbol.SymbolIterator;
import ghidra.program.model.symbol.SymbolType;
import ghidra.program.model.symbol.SourceType;
import ghidra.program.model.data.DataTypeManager;

public class ExportAnalysis extends GhidraScript {
    private static final int MAX_FUNCTIONS = 20000;
    private static final int MAX_DECOMPILES = 1200;
    private static final int FAST_DECOMPILES = 96;
    private static final long FAST_DECOMPILE_BUDGET_NS = 25_000_000_000L;
    private static final String HEX_DIGITS = "0123456789ABCDEF";
    private static final int MAX_INSTRUCTIONS = 250000;
    private static final int MAX_REFERENCES = 500000;
    private static final int MAX_BLOCKS = 75000;

    private static class Edge {
        String caller;
        String callee;
        String address;
        String callerAddress;
        String calleeAddress;
        Edge(String c, String d, String a, String from, String to) {
            caller = c; callee = d; address = a; callerAddress = from; calleeAddress = to;
        }
    }

    @Override
    protected void run() throws Exception {
        String[] args = getScriptArgs();
        if (args == null || args.length < 1) throw new IllegalArgumentException("Expected output JSON path.");
        if (args.length == 1 && args[0].equals("recover")) {
            if (getCurrentAnalysisOptionsAndValues(currentProgram).containsKey("Stack")) {
                setAnalysisOption(currentProgram, "Stack", "false");
            }
            println("Binary Atlas recovery: Stack analyzer disabled when available.");
            return;
        }
        String outputPath = args[0];
        boolean fast = args.length >= 4 && args[3].equals("fast");
        println("Binary Atlas phase: Preparing the function list…");
        FunctionManager manager = currentProgram.getFunctionManager();
        if (args.length >= 3) applyEdits(Path.of(args[1]), Path.of(args[2]));
        List<Function> functions = new ArrayList<Function>();
        FunctionIterator functionIterator = manager.getFunctions(true);
        while (functionIterator.hasNext() && functions.size() < MAX_FUNCTIONS) {
            monitor.checkCancelled();
            functions.add(functionIterator.next());
        }

        if (fast) {
            Set<Address> entries = new HashSet<>();
            var points = currentProgram.getSymbolTable().getExternalEntryPointIterator();
            while (points.hasNext()) entries.add(points.next());
            functions.sort(Comparator.comparing(function -> !entries.contains(function.getEntryPoint())));
        }

        println("Binary Atlas phase: Generating " + (fast ? "preview " : "") + "pseudocode…");
        DecompInterface decompiler = new DecompInterface();
        decompiler.setSimplificationStyle("decompile");
        decompiler.openProgram(currentProgram);
        StringBuilder functionJson = new StringBuilder();
        int attempted = 0;
        boolean fastLimited = false;
        long decompileStart = System.nanoTime();
        for (int i = 0; i < functions.size(); i++) {
            monitor.checkCancelled();
            Function function = functions.get(i);
            if (i > 0) functionJson.append(',');
            String pseudo = "";
            StringBuilder lines = new StringBuilder();
            boolean withinBudget = fast ? attempted < FAST_DECOMPILES && System.nanoTime() - decompileStart < FAST_DECOMPILE_BUDGET_NS
                : i < MAX_DECOMPILES;
            if (fast && !function.isExternal() && !withinBudget) fastLimited = true;
            if (!function.isExternal() && withinBudget) {
                attempted++;
                try {
                    DecompileResults result = decompiler.decompileFunction(function, fast ? 3 : 8, monitor);
                    if (fast && result != null && result.isTimedOut()) fastLimited = true;
                    if (result != null && result.decompileCompleted() && result.getDecompiledFunction() != null) {
                        pseudo = result.getDecompiledFunction().getC();
                        if (result.getCCodeMarkup() != null) {
                            for (ClangLine line : DecompilerUtils.toLines(result.getCCodeMarkup())) {
                                for (ClangToken token : line.getAllTokens()) {
                                    Address address = token.getMinAddress();
                                    if (address == null || !function.getBody().contains(address)) continue;
                                    if (lines.length() != 0) lines.append(',');
                                    lines.append("{\"Line\":").append(line.getLineNumber())
                                        .append(",\"Address\":").append(q(address.toString())).append('}');
                                    break;
                                }
                            }
                        }
                    }
                } catch (Exception ignored) { }
            }
            functionJson.append("{\"Name\":").append(q(function.getName()));
            functionJson.append(",\"Address\":").append(q(function.getEntryPoint().toString()));
            functionJson.append(",\"Size\":").append(function.getBody().getNumAddresses());
            functionJson.append(",\"Pseudocode\":").append(q(pseudo));
            functionJson.append(",\"Lines\":[").append(lines).append(']');
            functionJson.append(",\"Signature\":").append(q(function.getPrototypeString(false, false)));
            functionJson.append(",\"External\":").append(function.isExternal()).append('}');
        }
        decompiler.dispose();

        println("Binary Atlas phase: Exporting instructions, references and symbols…");
        Listing listing = currentProgram.getListing();
        InstructionIterator instructionIterator = listing.getInstructions(true);
        StringBuilder instructionJson = new StringBuilder();
        List<Edge> edges = new ArrayList<Edge>();
        Set<String> edgeKeys = new HashSet<String>();
        StringBuilder references = new StringBuilder();
        int referenceCount = 0;
        boolean referencesTruncated = false;
        int count = 0;
        while (instructionIterator.hasNext() && count < MAX_INSTRUCTIONS) {
            monitor.checkCancelled();
            Instruction instruction = instructionIterator.next();
            if (count > 0) instructionJson.append(',');
            Function owner = manager.getFunctionContaining(instruction.getAddress());
            String ownerName = owner == null ? "" : owner.getName();
            instructionJson.append("{\"Address\":").append(q(instruction.getAddress().toString()));
            instructionJson.append(",\"Bytes\":").append(q(bytes(instruction)));
            instructionJson.append(",\"Mnemonic\":").append(q(instruction.getMnemonicString()));
            instructionJson.append(",\"Operands\":").append(q(operands(instruction)));
            instructionJson.append(",\"Function\":").append(q(ownerName));
            instructionJson.append(",\"FunctionAddress\":").append(q(owner == null ? null : owner.getEntryPoint().toString()));
            AddressSourceInfo source = currentProgram.getMemory().getAddressSourceInfo(instruction.getAddress());
            if (source != null && source.getFileOffset() >= 0)
                instructionJson.append(",\"FileOffset\":").append(source.getFileOffset());
            instructionJson.append('}');
            for (Reference reference : instruction.getReferencesFrom()) {
                if (referenceCount < MAX_REFERENCES) {
                    if (referenceCount++ != 0) references.append(',');
                    references.append("{\"From\":").append(q(instruction.getAddress().toString()))
                        .append(",\"To\":").append(q(reference.getToAddress().toString()))
                        .append(",\"Kind\":").append(q(reference.getReferenceType().toString()))
                        .append(",\"Function\":").append(q(ownerName)).append('}');
                } else referencesTruncated = true;
                if (!reference.getReferenceType().isCall()) continue;
                Function target = manager.getFunctionAt(reference.getToAddress());
                if (target == null) target = manager.getFunctionContaining(reference.getToAddress());
                String callee = target == null ? reference.getToAddress().toString() : target.getName();
                String caller = owner == null ? "unknown" : owner.getName();
                String key = caller + "|" + callee + "|" + instruction.getAddress();
                if (edgeKeys.add(key)) edges.add(new Edge(caller, callee, instruction.getAddress().toString(),
                    owner == null ? instruction.getAddress().toString() : owner.getEntryPoint().toString(),
                    target == null ? reference.getToAddress().toString() : target.getEntryPoint().toString()));
            }
            count++;
        }
        StringBuilder edgeJson = new StringBuilder();
        for (int i = 0; i < edges.size(); i++) {
            if (i > 0) edgeJson.append(',');
            Edge edge = edges.get(i);
            edgeJson.append("{\"Caller\":").append(q(edge.caller));
            edgeJson.append(",\"Callee\":").append(q(edge.callee));
            edgeJson.append(",\"Address\":").append(q(edge.address));
            edgeJson.append(",\"CallerAddress\":").append(q(edge.callerAddress));
            edgeJson.append(",\"CalleeAddress\":").append(q(edge.calleeAddress)).append('}');
        }

        StringBuilder blocks = new StringBuilder();
        BasicBlockModel blockModel = new BasicBlockModel(currentProgram);
        CodeBlockIterator iterator = blockModel.getCodeBlocks(monitor);
        int blockCount = 0;
        while (iterator.hasNext() && blockCount < MAX_BLOCKS) {
            monitor.checkCancelled();
            CodeBlock block = iterator.next();
            Address start = block.getFirstStartAddress();
            Function owner = manager.getFunctionContaining(start);
            if (owner == null) continue;
            if (blockCount++ != 0) blocks.append(',');
            blocks.append("{\"Address\":").append(q(start.toString()))
                .append(",\"FunctionAddress\":").append(q(owner.getEntryPoint().toString()))
                .append(",\"End\":").append(q(block.getMaxAddress().toString()))
                .append(",\"Targets\":[");
            boolean first = true;
            CodeBlockReferenceIterator destinations = block.getDestinations(monitor);
            while (destinations.hasNext()) {
                CodeBlockReference destination = destinations.next();
                Address target = destination.getDestinationAddress();
                if (destination.getFlowType().isCall() || !owner.getBody().contains(target)) continue;
                if (!first) blocks.append(',');
                first = false;
                blocks.append(q(target.toString()));
            }
            blocks.append("]}");
        }

        StringBuilder symbols = new StringBuilder();
        SymbolIterator symbolIterator = currentProgram.getSymbolTable().getAllSymbols(false);
        int symbolCount = 0;
        while (symbolIterator.hasNext() && symbolCount < 100000) {
            monitor.checkCancelled();
            Symbol symbol = symbolIterator.next();
            Address address = symbol.getAddress();
            if (symbol.getSymbolType() != SymbolType.LABEL || !address.isMemoryAddress()) continue;
            if (symbolCount++ > 0) symbols.append(',');
            symbols.append("{\"Name\":").append(q(symbol.getName(true)))
                .append(",\"Address\":").append(q(address.toString()));
            AddressSourceInfo source = currentProgram.getMemory().getAddressSourceInfo(address);
            if (source != null && source.getFileOffset() >= 0)
                symbols.append(",\"FileOffset\":").append(source.getFileOffset());
            symbols.append('}');
        }

        try (Writer writer = new OutputStreamWriter(new FileOutputStream(outputPath), StandardCharsets.UTF_8)) {
            writer.write("{\"Engine\":\"Ghidra\",\"Functions\":[");
            writer.write(functionJson.toString());
            writer.write("],\"Instructions\":[");
            writer.write(instructionJson.toString());
            writer.write("],\"CallEdges\":[");
            writer.write(edgeJson.toString());
            writer.write("],\"References\":[");
            writer.write(references.toString());
            writer.write("],\"Blocks\":[");
            writer.write(blocks.toString());
            writer.write("],\"MemorySymbols\":[");
            writer.write(symbols.toString());
            writer.write("],\"FastDecompileLimited\":" + fastLimited);
            writer.write(",\"ResultsLimited\":" + (instructionIterator.hasNext() || iterator.hasNext()
                || functionIterator.hasNext() || symbolIterator.hasNext() || (!fast && functions.size() > MAX_DECOMPILES) || referencesTruncated) + "}");
        }
        println("Binary Atlas exported " + functions.size() + " functions and " + count + " instructions.");
    }

    private void applyEdits(Path declarations, Path edits) throws Exception {
        try {
            if (Files.size(declarations) > 0) {
                CParser parser = new CParser(currentProgram.getDataTypeManager(), true, new DataTypeManager[0]);
                parser.setMonitor(monitor);
                try (var input = Files.newInputStream(declarations)) { parser.parse(input); }
                if (!parser.didParseSucceed()) throw new IllegalArgumentException(parser.getParseMessages());
            }
            FunctionSignatureParser parser = new FunctionSignatureParser(currentProgram.getDataTypeManager(), null);
            for (String row : Files.readAllLines(edits, StandardCharsets.UTF_8)) {
                monitor.checkCancelled();
                String[] fields = row.split("\t", -1);
                Address address = currentProgram.getAddressFactory().getAddress(fields[1]);
                if (address == null) throw new IllegalArgumentException("Invalid address " + fields[1]);
                String value = new String(Base64.getDecoder().decode(fields[2]), StandardCharsets.UTF_8);
                Function function = currentProgram.getFunctionManager().getFunctionAt(address);
                switch (fields[0]) {
                    case "name":
                        if (function == null) throw new IllegalArgumentException("No function at " + address);
                        function.setName(value, SourceType.USER_DEFINED);
                        break;
                    case "signature":
                        if (function == null) throw new IllegalArgumentException("No function at " + address);
                        var signature = parser.parse(function.getSignature(), value);
                        if (!new ApplyFunctionSignatureCmd(address, signature, SourceType.USER_DEFINED).applyTo(currentProgram, monitor))
                            throw new IllegalArgumentException("Unable to apply signature at " + address);
                        break;
                    case "comment":
                        var unit = currentProgram.getListing().getCodeUnitAt(address);
                        if (unit != null) unit.setComment(ghidra.program.model.listing.CommentType.EOL, value);
                        break;
                    default: throw new IllegalArgumentException("Unknown project edit.");
                }
            }
        } catch (Exception e) {
            printerr("Binary Atlas could not apply project types or annotations: " + e.getMessage());
            throw e;
        }
    }

    private String operands(Instruction instruction) {
        StringBuilder value = new StringBuilder();
        for (int i = 0; i < instruction.getNumOperands(); i++) {
            if (i > 0) value.append(", ");
            value.append(instruction.getDefaultOperandRepresentation(i));
        }
        return value.toString();
    }

    private String bytes(Instruction instruction) {
        try {
            byte[] raw = instruction.getBytes();
            StringBuilder value = new StringBuilder();
            for (int i = 0; i < raw.length; i++) {
                if (i > 0) value.append(' ');
                int b = raw[i] & 0xff;
                value.append(HEX_DIGITS.charAt(b >>> 4)).append(HEX_DIGITS.charAt(b & 15));
            }
            return value.toString();
        } catch (Exception e) { return ""; }
    }

    private String q(String value) {
        if (value == null) return "null";
        StringBuilder result = new StringBuilder("\"");
        for (int i = 0; i < value.length(); i++) {
            char c = value.charAt(i);
            switch (c) {
                case '\\': result.append("\\\\"); break;
                case '"': result.append("\\\""); break;
                case '\n': result.append("\\n"); break;
                case '\r': result.append("\\r"); break;
                case '\t': result.append("\\t"); break;
                default:
                    if (c < 0x20) result.append(String.format("\\u%04x", (int)c));
                    else result.append(c);
            }
        }
        return result.append('"').toString();
    }
}
