// Dumps Decompiled C functions, String XREFs, and Import Address Table (IAT) callers to a structured directory.
// @category GameModToolkit
// @author GameModToolkit

import java.io.BufferedWriter;
import java.io.File;
import java.io.FileOutputStream;
import java.io.OutputStreamWriter;
import java.io.PrintWriter;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

import ghidra.app.decompiler.DecompInterface;
import ghidra.app.decompiler.DecompileOptions;
import ghidra.app.decompiler.DecompileResults;
import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.Address;
import ghidra.program.model.listing.Data;
import ghidra.program.model.listing.DataIterator;
import ghidra.program.model.listing.Function;
import ghidra.program.model.listing.FunctionIterator;
import ghidra.program.model.listing.FunctionManager;
import ghidra.program.model.listing.Instruction;
import ghidra.program.model.listing.InstructionIterator;
import ghidra.program.model.listing.Listing;
import ghidra.program.model.symbol.ExternalLocation;
import ghidra.program.model.symbol.ExternalLocationIterator;
import ghidra.program.model.symbol.ExternalManager;
import ghidra.program.model.symbol.Reference;
import ghidra.program.model.symbol.ReferenceIterator;
import ghidra.program.model.symbol.ReferenceManager;
import ghidra.program.model.symbol.Symbol;
import ghidra.program.model.symbol.SymbolIterator;
import ghidra.program.model.symbol.SymbolTable;

public class DumpBinaryAnalysis extends GhidraScript {

    private static String escapeJson(String s) {
        if (s == null) {
            return "";
        }
        StringBuilder sb = new StringBuilder(s.length() + 16);
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            switch (c) {
                case '"': sb.append("\\\""); break;
                case '\\': sb.append("\\\\"); break;
                case '\b': sb.append("\\b"); break;
                case '\f': sb.append("\\f"); break;
                case '\n': sb.append("\\n"); break;
                case '\r': sb.append("\\r"); break;
                case '\t': sb.append("\\t"); break;
                default:
                    if (c < 0x20 || c > 0x7E) {
                        sb.append(String.format("\\u%04x", (int) c));
                    } else {
                        sb.append(c);
                    }
            }
        }
        return sb.toString();
    }

    private static String sanitizeFilename(String name) {
        if (name == null || name.isEmpty()) {
            return "unnamed";
        }
        String clean = name.replaceAll("[^a-zA-Z0-9_\\-\\.]", "_");
        if (clean.length() > 64) {
            clean = clean.substring(0, 64);
        }
        return clean;
    }

    private static PrintWriter openUtf8Writer(File file) throws Exception {
        return new PrintWriter(new BufferedWriter(
            new OutputStreamWriter(new FileOutputStream(file), StandardCharsets.UTF_8)));
    }

    private void autoPromoteX86Thiscall(Function fn, Listing listing, boolean isX86_32) {
        if (!isX86_32 || fn == null) {
            return;
        }
        String cc = fn.getCallingConventionName();
        if (cc != null && !cc.equals("unknown") && !cc.equals("default") && !cc.equals("__stdcall")) {
            return;
        }
        InstructionIterator it = listing.getInstructions(fn.getBody(), true);
        int checked = 0;
        while (it.hasNext() && checked < 24) {
            Instruction ins = it.next();
            checked++;
            String mnem = ins.getMnemonicString().toUpperCase();
            if (mnem.startsWith("CALL") || mnem.startsWith("RET")) {
                break;
            }
            if (mnem.equals("XOR") || mnem.equals("SUB")) {
                String op0 = ins.getNumOperands() > 0 ? ins.getDefaultOperandRepresentation(0).toUpperCase() : "";
                String op1 = ins.getNumOperands() > 1 ? ins.getDefaultOperandRepresentation(1).toUpperCase() : "";
                if (op0.equals("ECX") && op1.equals("ECX")) {
                    break; // Zeroes ECX before reading
                }
            }
            // Check if instruction reads ECX (e.g., MOV reg, ECX or [ECX + off])
            int numOps = ins.getNumOperands();
            for (int opIdx = 0; opIdx < numOps; opIdx++) {
                String rep = ins.getDefaultOperandRepresentation(opIdx).toUpperCase();
                if (rep.contains("[ECX") || (opIdx > 0 && (rep.equals("ECX") || rep.contains("ECX")))) {
                    try {
                        fn.setCallingConvention("__thiscall");
                    } catch (Exception ignored) {
                    }
                    return;
                }
            }
            // Check if instruction overwrites ECX as destination operand 0
            if (numOps > 0) {
                String op0 = ins.getDefaultOperandRepresentation(0).toUpperCase();
                if (op0.equals("ECX") && (mnem.equals("MOV") || mnem.equals("LEA") || mnem.equals("POP"))) {
                    break;
                }
            }
        }
    }

    @Override
    protected void run() throws Exception {
        String[] args = getScriptArgs();
        File outDir;
        if (args.length > 0 && !args[0].trim().isEmpty()) {
            outDir = new File(args[0].trim());
        } else {
            outDir = new File(System.getProperty("user.dir"), "ghidra_dump_" + currentProgram.getName());
        }

        File decompDir = new File(outDir, "decompiled");
        decompDir.mkdirs();

        println("[DumpBinaryAnalysis] Output directory: " + outDir.getAbsolutePath());

        Listing listing = currentProgram.getListing();
        FunctionManager funcManager = currentProgram.getFunctionManager();
        ReferenceManager refManager = currentProgram.getReferenceManager();
        SymbolTable symTable = currentProgram.getSymbolTable();
        ExternalManager extManager = currentProgram.getExternalManager();

        // 1. Dump String Cross-References (XREFs)
        println("[DumpBinaryAnalysis] Scanning defined strings and XREFs...");
        File stringsMdFile = new File(outDir, "strings_xrefs.md");
        File stringsJsonFile = new File(outDir, "strings_xrefs.json");
        int stringCount = 0;
        int stringWithXrefCount = 0;

        try (PrintWriter mdOut = openUtf8Writer(stringsMdFile);
             PrintWriter jsonOut = openUtf8Writer(stringsJsonFile)) {

            mdOut.println("# String Cross-References (XREFs)");
            mdOut.println();
            mdOut.println("- **Binary**: `" + currentProgram.getName() + "`");
            mdOut.println("- **Image Base**: `0x" + currentProgram.getImageBase().toString() + "`");
            mdOut.println();
            mdOut.println("| Address | String Value | Referencing Functions (XREFs) |");
            mdOut.println("| :--- | :--- | :--- |");

            jsonOut.println("[");
            boolean firstJson = true;

            DataIterator dataIter = listing.getDefinedData(true);
            while (dataIter.hasNext() && !monitor.isCancelled()) {
                Data data = dataIter.next();
                if (!data.hasStringValue()) {
                    continue;
                }
                Object valObj = data.getValue();
                String strVal = (valObj != null) ? valObj.toString() : data.getDefaultValueRepresentation();
                if (strVal == null || strVal.length() < 2) {
                    continue;
                }

                stringCount++;
                Address strAddr = data.getAddress();
                ReferenceIterator refIter = refManager.getReferencesTo(strAddr);
                List<String> xrefList = new ArrayList<>();
                while (refIter.hasNext()) {
                    Reference ref = refIter.next();
                    Address fromAddr = ref.getFromAddress();
                    Function caller = funcManager.getFunctionContaining(fromAddr);
                    String callerDesc = (caller != null)
                        ? (caller.getName() + "@0x" + caller.getEntryPoint().toString() + " (from 0x" + fromAddr.toString() + ")")
                        : ("0x" + fromAddr.toString());
                    xrefList.add(callerDesc);
                }

                if (!xrefList.isEmpty()) {
                    stringWithXrefCount++;
                }

                String displayStr = strVal.replace("\r", "\\r").replace("\n", "\\n").replace("|", "\\|");
                if (displayStr.length() > 120) {
                    displayStr = displayStr.substring(0, 120) + "...";
                }
                String xrefsJoined = xrefList.isEmpty() ? "_(no direct xrefs)_" : String.join(", ", xrefList);
                mdOut.println("| `0x" + strAddr.toString() + "` | `" + displayStr + "` | " + xrefsJoined + " |");

                if (!firstJson) {
                    jsonOut.println(",");
                }
                firstJson = false;
                jsonOut.print("  {\"address\": \"0x" + strAddr.toString() + "\", \"value\": \"" + escapeJson(strVal) + "\", \"xrefs\": [");
                for (int i = 0; i < xrefList.size(); i++) {
                    if (i > 0) jsonOut.print(", ");
                    jsonOut.print("\"" + escapeJson(xrefList.get(i)) + "\"");
                }
                jsonOut.print("]}");
            }
            jsonOut.println();
            jsonOut.println("]");
        }

        // 2. Dump Import Address Table (IAT) & External Callers
        println("[DumpBinaryAnalysis] Scanning Import Address Table (IAT) callers...");
        File iatMdFile = new File(outDir, "iat_callers.md");
        File iatJsonFile = new File(outDir, "iat_callers.json");
        int importCount = 0;

        try (PrintWriter mdOut = openUtf8Writer(iatMdFile);
             PrintWriter jsonOut = openUtf8Writer(iatJsonFile)) {

            mdOut.println("# Import Address Table (IAT) Callers");
            mdOut.println();
            mdOut.println("| Library | Imported Function | Thunk / IAT Address | Calling Functions (XREFs) |");
            mdOut.println("| :--- | :--- | :--- | :--- |");

            jsonOut.println("[");
            boolean firstJson = true;

            String[] extNames = extManager.getExternalLibraryNames();
            for (String libName : extNames) {
                ExternalLocationIterator extIter = extManager.getExternalLocations(libName);
                while (extIter.hasNext() && !monitor.isCancelled()) {
                    ExternalLocation extLoc = extIter.next();
                    importCount++;
                    String symName = extLoc.getLabel();
                    Address extAddr = extLoc.getAddress();
                    Symbol sym = extLoc.getSymbol();

                    Set<String> callerSet = new LinkedHashSet<>();
                    List<String> thunkAddrs = new ArrayList<>();

                    if (sym != null) {
                        Reference[] refs = sym.getReferences();
                        for (Reference ref : refs) {
                            Address fromAddr = ref.getFromAddress();
                            Function fn = funcManager.getFunctionContaining(fromAddr);
                            if (fn != null) {
                                if (fn.isThunk()) {
                                    thunkAddrs.add("0x" + fn.getEntryPoint().toString());
                                    ReferenceIterator thunkRefs = refManager.getReferencesTo(fn.getEntryPoint());
                                    while (thunkRefs.hasNext()) {
                                        Reference tr = thunkRefs.next();
                                        Function callerFn = funcManager.getFunctionContaining(tr.getFromAddress());
                                        if (callerFn != null) {
                                            callerSet.add(callerFn.getName() + "@0x" + callerFn.getEntryPoint().toString() + " (0x" + tr.getFromAddress().toString() + ")");
                                        } else {
                                            callerSet.add("0x" + tr.getFromAddress().toString());
                                        }
                                    }
                                } else {
                                    callerSet.add(fn.getName() + "@0x" + fn.getEntryPoint().toString() + " (0x" + fromAddr.toString() + ")");
                                }
                            } else {
                                thunkAddrs.add("0x" + fromAddr.toString());
                                ReferenceIterator iatRefs = refManager.getReferencesTo(fromAddr);
                                while (iatRefs.hasNext()) {
                                    Reference ir = iatRefs.next();
                                    Function callerFn = funcManager.getFunctionContaining(ir.getFromAddress());
                                    if (callerFn != null) {
                                        callerSet.add(callerFn.getName() + "@0x" + callerFn.getEntryPoint().toString() + " (0x" + ir.getFromAddress().toString() + ")");
                                    } else {
                                        callerSet.add("0x" + ir.getFromAddress().toString());
                                    }
                                }
                            }
                        }
                    }

                    String thunkStr = thunkAddrs.isEmpty()
                        ? (extAddr != null ? "0x" + extAddr.toString() : "N/A")
                        : String.join(", ", thunkAddrs);
                    String callersStr = callerSet.isEmpty() ? "_(no direct callers)_" : String.join(", ", callerSet);

                    mdOut.println("| `" + libName + "` | `" + symName + "` | `" + thunkStr + "` | " + callersStr + " |");

                    if (!firstJson) {
                        jsonOut.println(",");
                    }
                    firstJson = false;
                    jsonOut.print("  {\"library\": \"" + escapeJson(libName) + "\", \"function\": \"" + escapeJson(symName) + "\", \"thunks\": \"" + escapeJson(thunkStr) + "\", \"callers\": [");
                    int idx = 0;
                    for (String c : callerSet) {
                        if (idx++ > 0) jsonOut.print(", ");
                        jsonOut.print("\"" + escapeJson(c) + "\"");
                    }
                    jsonOut.print("]}");
                }
            }

            jsonOut.println();
            jsonOut.println("]");
        }

        // 3. Decompile All Non-Thunk, Non-External Functions
        println("[DumpBinaryAnalysis] Initializing Decompiler...");
        DecompInterface decomp = new DecompInterface();
        DecompileOptions options = new DecompileOptions();
        decomp.setOptions(options);
        decomp.toggleCCode(true);
        decomp.toggleSyntaxTree(true);
        decomp.setSimplificationStyle("decompile");
        decomp.openProgram(currentProgram);

        File funcIndexMd = new File(outDir, "functions_index.md");
        File funcIndexJson = new File(outDir, "functions_index.json");
        File allDecompFile = new File(outDir, "all_functions.c");

        int totalFuncs = 0;
        int decompiledFuncs = 0;

        try (PrintWriter indexMdOut = openUtf8Writer(funcIndexMd);
             PrintWriter indexJsonOut = openUtf8Writer(funcIndexJson);
             PrintWriter allCOut = openUtf8Writer(allDecompFile)) {

            indexMdOut.println("# Function Index");
            indexMdOut.println();
            indexMdOut.println("| Entry Point | Function Name | Size (Bytes) | Calling Conv | Signature | Decompiled File |");
            indexMdOut.println("| :--- | :--- | :--- | :--- | :--- | :--- |");

            indexJsonOut.println("[");
            boolean firstFuncJson = true;

            allCOut.println("/*");
            allCOut.println(" * Combined Decompiled Functions for: " + currentProgram.getName());
            allCOut.println(" * Architecture: " + currentProgram.getLanguageID().getIdAsString());
            allCOut.println(" * Compiler Spec: " + currentProgram.getCompilerSpec().getCompilerSpecID().getIdAsString());
            allCOut.println(" * Image Base: 0x" + currentProgram.getImageBase().toString());
            allCOut.println(" */");
            allCOut.println();

            boolean isX86_32 = currentProgram.getLanguageID().getIdAsString().startsWith("x86:LE:32");
            FunctionIterator funcIter = funcManager.getFunctions(true);
            while (funcIter.hasNext() && !monitor.isCancelled()) {
                Function fn = funcIter.next();
                totalFuncs++;

                if (fn.isExternal() || fn.isThunk()) {
                    continue;
                }

                autoPromoteX86Thiscall(fn, listing, isX86_32);

                Address entry = fn.getEntryPoint();
                String addrHex = "0x" + entry.toString();
                String fnName = fn.getName();
                long bodySize = fn.getBody().getNumAddresses();
                String cconv = fn.getCallingConventionName();
                String sig = fn.getPrototypeString(false, false);

                String fileName = sanitizeFilename(fnName) + "_" + entry.toString() + ".c";
                File fnFile = new File(decompDir, fileName);

                DecompileResults res = decomp.decompileFunction(fn, 60, monitor);
                String cCode = null;
                if (res != null && res.decompileCompleted() && res.getDecompiledFunction() != null) {
                    cCode = res.getDecompiledFunction().getC();
                }

                if (cCode == null || cCode.trim().isEmpty()) {
                    cCode = "// Decompilation failed or timed out for " + fnName + " at " + addrHex + "\n";
                } else {
                    decompiledFuncs++;
                }

                // Collect callers & callees
                Set<Function> callers = fn.getCallingFunctions(monitor);
                Set<Function> callees = fn.getCalledFunctions(monitor);

                try (PrintWriter fnOut = openUtf8Writer(fnFile)) {
                    fnOut.println("// ============================================================================");
                    fnOut.println("// Function: " + fnName);
                    fnOut.println("// Address:  " + addrHex);
                    fnOut.println("// Size:     " + bodySize + " bytes");
                    fnOut.println("// Signature: " + sig);
                    if (!callers.isEmpty()) {
                        List<String> callerNames = new ArrayList<>();
                        for (Function c : callers) {
                            callerNames.add(c.getName() + "@0x" + c.getEntryPoint().toString());
                        }
                        fnOut.println("// Callers:  " + String.join(", ", callerNames));
                    }
                    if (!callees.isEmpty()) {
                        List<String> calleeNames = new ArrayList<>();
                        for (Function c : callees) {
                            calleeNames.add(c.getName() + "@0x" + c.getEntryPoint().toString());
                        }
                        fnOut.println("// Callees:  " + String.join(", ", calleeNames));
                    }
                    fnOut.println("// ============================================================================");
                    fnOut.println(cCode);
                    fnOut.println();
                    fnOut.println("/* ============================================================================");
                    fnOut.println(" * DISASSEMBLY (Ghidra Instruction Listing)");
                    fnOut.println(" * Format: VA | Raw Hex Bytes | Mnemonic & Operands");
                    fnOut.println(" * ============================================================================ */");
                    fnOut.println("/*");
                    InstructionIterator instrIter = listing.getInstructions(fn.getBody(), true);
                    while (instrIter.hasNext() && !monitor.isCancelled()) {
                        Instruction instr = instrIter.next();
                        byte[] rawBytes = instr.getBytes();
                        StringBuilder hexSb = new StringBuilder();
                        for (int bi = 0; bi < rawBytes.length; bi++) {
                            if (bi > 0) hexSb.append(' ');
                            hexSb.append(String.format("%02x", rawBytes[bi] & 0xFF));
                        }
                        fnOut.println(String.format("  0x%s | %-26s | %s",
                            instr.getAddress().toString(),
                            hexSb.toString(),
                            instr.toString()));
                    }
                    fnOut.println("*/");
                }

                allCOut.println("// ============================================================================");
                allCOut.println("// Function: " + fnName + " (" + addrHex + ") [" + bodySize + " bytes]");
                allCOut.println("// File: decompiled/" + fileName);
                allCOut.println("// ============================================================================");
                allCOut.println(cCode);
                allCOut.println();

                String relPath = "decompiled/" + fileName;
                indexMdOut.println("| `" + addrHex + "` | `" + fnName + "` | " + bodySize + " | `" + cconv + "` | `" + sig.replace("|", "\\|") + "` | [`" + fileName + "`](" + relPath + ") |");

                if (!firstFuncJson) {
                    indexJsonOut.println(",");
                }
                firstFuncJson = false;
                indexJsonOut.print("  {\"address\": \"" + addrHex + "\", \"name\": \"" + escapeJson(fnName) + "\", \"size\": " + bodySize + ", \"calling_convention\": \"" + escapeJson(cconv) + "\", \"signature\": \"" + escapeJson(sig) + "\", \"file\": \"" + escapeJson(relPath) + "\"}");
            }

            indexJsonOut.println();
            indexJsonOut.println("]");
        } finally {
            decomp.dispose();
        }

        // 4. Write SUMMARY.md
        File summaryFile = new File(outDir, "SUMMARY.md");
        try (PrintWriter sumOut = openUtf8Writer(summaryFile)) {
            sumOut.println("# Ghidra Headless Analysis Summary: `" + currentProgram.getName() + "`");
            sumOut.println();
            sumOut.println("## Binary Metadata");
            sumOut.println("- **Executable Path**: `" + currentProgram.getExecutablePath() + "`");
            sumOut.println("- **Format**: `" + currentProgram.getExecutableFormat() + "`");
            sumOut.println("- **Language / Arch**: `" + currentProgram.getLanguageID().getIdAsString() + "`");
            sumOut.println("- **Compiler Spec**: `" + currentProgram.getCompilerSpec().getCompilerSpecID().getIdAsString() + "`");
            sumOut.println("- **Image Base**: `0x" + currentProgram.getImageBase().toString() + "`");
            sumOut.println("- **Total Functions**: " + totalFuncs + " (" + decompiledFuncs + " internal functions decompiled)");
            sumOut.println("- **Defined Strings**: " + stringCount + " (" + stringWithXrefCount + " with direct XREFs)");
            sumOut.println("- **Imported Symbols (IAT)**: " + importCount);
            sumOut.println();
            sumOut.println("## Generated Artifacts");
            sumOut.println("- [`functions_index.md`](functions_index.md) / [`functions_index.json`](functions_index.json) — Address, size, calling convention, and prototype of every decompiled function.");
            sumOut.println("- [`all_functions.c`](all_functions.c) — Combined C decompilation of all functions (ideal for fast `grep` / `rg` searches).");
            sumOut.println("- `decompiled/` — Individual `.c` files per function with caller/callee XREF headers.");
            sumOut.println("- [`strings_xrefs.md`](strings_xrefs.md) / [`strings_xrefs.json`](strings_xrefs.json) — All defined strings and the exact functions/addresses that reference them.");
            sumOut.println("- [`iat_callers.md`](iat_callers.md) / [`iat_callers.json`](iat_callers.json) — Imported DLL APIs and every internal function that calls them.");
        }

        println("[DumpBinaryAnalysis] Completed! Decompiled " + decompiledFuncs + " functions, " + stringCount + " strings, " + importCount + " imports.");
    }
}
