// Imports C headers + verified symbol/prototype manifests into Ghidra, updates calling conventions,
// re-decompiles every internal function, and dumps the full structured analysis directory.
// @category GameModToolkit
// @author DecompEngine

import java.io.BufferedReader;
import java.io.BufferedWriter;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.io.PrintWriter;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Set;

import ghidra.app.cmd.data.CreateDataCmd;
import ghidra.app.cmd.function.ApplyFunctionSignatureCmd;
import ghidra.app.decompiler.DecompInterface;
import ghidra.app.decompiler.DecompileOptions;
import ghidra.app.decompiler.DecompileResults;
import ghidra.app.script.GhidraScript;
import ghidra.app.util.cparser.C.CParserUtils;
import ghidra.app.util.parser.FunctionSignatureParser;
import ghidra.program.model.address.Address;
import ghidra.program.model.address.AddressFactory;
import ghidra.program.model.data.DataType;
import ghidra.program.model.data.DataTypeManager;
import ghidra.program.model.data.FunctionDefinitionDataType;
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
import ghidra.program.model.symbol.Namespace;
import ghidra.program.model.symbol.Reference;
import ghidra.program.model.symbol.ReferenceIterator;
import ghidra.program.model.symbol.ReferenceManager;
import ghidra.program.model.symbol.SourceType;
import ghidra.program.model.symbol.Symbol;
import ghidra.program.model.symbol.SymbolTable;

public class ApplyTypesAndRedump extends GhidraScript {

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

    private DataType findDataTypeByName(DataTypeManager dtm, String name) {
        if (name == null || name.trim().isEmpty()) {
            return null;
        }
        String clean = name.trim();
        boolean isPtr = false;
        while (clean.endsWith("*")) {
            isPtr = true;
            clean = clean.substring(0, clean.length() - 1).trim();
        }
        if (clean.startsWith("struct ")) {
            clean = clean.substring(7).trim();
        }
        List<DataType> matches = new ArrayList<>();
        dtm.findDataTypes(clean, matches);
        if (matches.isEmpty()) {
            return null;
        }
        DataType base = matches.get(0);
        return isPtr ? dtm.getPointer(base) : base;
    }

    private void applyHeaders(String semicolonHeaders, DataTypeManager dtm) {
        if (semicolonHeaders == null || semicolonHeaders.trim().isEmpty()) {
            return;
        }
        String[] paths = semicolonHeaders.split(";");
        List<String> validFiles = new ArrayList<>();
        Set<String> incDirs = new LinkedHashSet<>();
        for (String raw : paths) {
            String p = raw.trim();
            if (p.isEmpty()) {
                continue;
            }
            File f = new File(p);
            if (f.exists() && f.isFile()) {
                validFiles.add(f.getAbsolutePath());
                if (f.getParentFile() != null) {
                    incDirs.add(f.getParentFile().getAbsolutePath());
                }
            } else {
                println("[ApplyTypesAndRedump] Warning: header not found: " + p);
            }
        }
        if (validFiles.isEmpty()) {
            return;
        }
        String[] filenames = validFiles.toArray(new String[0]);
        String[] includePaths = incDirs.toArray(new String[0]);
        String[] cppArgs = new String[] { "-D__GHIDRA__", "-D_WIN32", "-v0" };
        try {
            CParserUtils.CParseResults res = CParserUtils.parseHeaderFiles(
                new DataTypeManager[] { dtm },
                filenames,
                includePaths,
                cppArgs,
                dtm,
                monitor
            );
            println("[ApplyTypesAndRedump] Parsed " + validFiles.size() + " C header(s) | success=" + res.successful());
            if (!res.successful()) {
                println("[ApplyTypesAndRedump] CParser messages:\n" + res.getFormattedParseMessage("headers"));
            }
        } catch (Exception e) {
            println("[ApplyTypesAndRedump] Header parse failed: " + e.getMessage());
            e.printStackTrace();
        }
    }

    private void applyManifest(File manifestFile, DataTypeManager dtm) {
        if (manifestFile == null || !manifestFile.exists()) {
            return;
        }
        AddressFactory addrFactory = currentProgram.getAddressFactory();
        FunctionManager funcManager = currentProgram.getFunctionManager();
        SymbolTable symTable = currentProgram.getSymbolTable();
        Listing listing = currentProgram.getListing();
        FunctionSignatureParser sigParser = new FunctionSignatureParser(dtm, null);

        int fnRenamed = 0;
        int fnSigApplied = 0;
        int fnCconvSet = 0;
        int globalsApplied = 0;
        int singletonsApplied = 0;

        try (BufferedReader br = new BufferedReader(
                new InputStreamReader(new FileInputStream(manifestFile), StandardCharsets.UTF_8))) {
            String line;
            while ((line = br.readLine()) != null && !monitor.isCancelled()) {
                if (line.trim().isEmpty() || line.startsWith("#")) {
                    continue;
                }
                String[] parts = line.split("\t", -1);
                if (parts.length < 3) {
                    continue;
                }
                String kind = parts[0].trim();
                Address addr;
                try {
                    addr = addrFactory.getAddress(parts[1].trim());
                } catch (Exception e) {
                    continue;
                }
                if (addr == null) {
                    continue;
                }

                if (kind.equals("FUNC")) {
                    String fullSym = parts[2].trim();
                    String cconv = parts.length > 3 ? parts[3].trim() : "";
                    String cSig = parts.length > 4 ? parts[4].trim() : "";
                    Function fn = funcManager.getFunctionAt(addr);
                    if (fn == null) {
                        continue;
                    }
                    try {
                        if (fullSym.contains("::")) {
                            int sep = fullSym.indexOf("::");
                            String clsName = fullSym.substring(0, sep);
                            String methName = fullSym.substring(sep + 2);
                            Namespace ns = symTable.getOrCreateNameSpace(
                                currentProgram.getGlobalNamespace(), clsName, SourceType.USER_DEFINED);
                            fn.setParentNamespace(ns);
                            fn.setName(methName, SourceType.USER_DEFINED);
                        } else if (!fullSym.isEmpty()) {
                            fn.setName(fullSym, SourceType.USER_DEFINED);
                        }
                        fnRenamed++;
                    } catch (Exception ignored) {
                    }

                    if (!cconv.isEmpty()) {
                        try {
                            fn.setCallingConvention(cconv);
                            fnCconvSet++;
                        } catch (Exception ignored) {
                        }
                    }

                    if (!cSig.isEmpty()) {
                        try {
                            FunctionDefinitionDataType fdt = sigParser.parse(fn.getSignature(), cSig);
                            if (fdt != null) {
                                ApplyFunctionSignatureCmd cmd = new ApplyFunctionSignatureCmd(
                                    addr, fdt, SourceType.USER_DEFINED);
                                if (cmd.applyTo(currentProgram, monitor)) {
                                    fnSigApplied++;
                                }
                            }
                        } catch (Exception ignored) {
                        }
                    }
                } else if (kind.equals("GLOBAL")) {
                    String gName = parts[2].trim();
                    String gType = parts.length > 3 ? parts[3].trim() : "";
                    if (!gName.isEmpty()) {
                        try {
                            symTable.createLabel(addr, gName, SourceType.USER_DEFINED);
                            globalsApplied++;
                        } catch (Exception ignored) {
                        }
                    }
                    if (!gType.isEmpty() && listing.getInstructionAt(addr) == null) {
                        DataType dt = findDataTypeByName(dtm, gType);
                        if (dt != null && dt.getLength() > 0) {
                            try {
                                listing.clearCodeUnits(addr, addr.add(dt.getLength() - 1), false);
                                new CreateDataCmd(addr, dt).applyTo(currentProgram);
                            } catch (Exception ignored) {
                            }
                        }
                    }
                } else if (kind.equals("SINGLETON")) {
                    String clsName = parts[2].trim();
                    if (!clsName.isEmpty()) {
                        try {
                            symTable.createLabel(addr, "g_" + clsName, SourceType.USER_DEFINED);
                            singletonsApplied++;
                        } catch (Exception ignored) {
                        }
                        DataType dt = findDataTypeByName(dtm, clsName);
                        if (dt != null && dt.getLength() > 0 && listing.getInstructionAt(addr) == null) {
                            try {
                                listing.clearCodeUnits(addr, addr.add(dt.getLength() - 1), false);
                                new CreateDataCmd(addr, dt).applyTo(currentProgram);
                            } catch (Exception ignored) {
                            }
                        }
                    }
                }
            }
        } catch (Exception e) {
            println("[ApplyTypesAndRedump] Error reading manifest: " + e.getMessage());
        }

        println(String.format(
            "[ApplyTypesAndRedump] Manifest applied: funcs=%d, cconv=%d, sigs=%d, globals=%d, singletons=%d",
            fnRenamed, fnCconvSet, fnSigApplied, globalsApplied, singletonsApplied));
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
                    break;
                }
            }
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
        File outDir = (args.length > 0 && !args[0].trim().isEmpty())
            ? new File(args[0].trim())
            : new File(System.getProperty("user.dir"), "ghidra_dump_" + currentProgram.getName());
        File manifestFile = (args.length > 1 && !args[1].trim().isEmpty())
            ? new File(args[1].trim())
            : null;
        String semicolonHeaders = args.length > 2 ? args[2] : "";

        File decompDir = new File(outDir, "decompiled");
        decompDir.mkdirs();

        DataTypeManager dtm = currentProgram.getDataTypeManager();
        int txId = currentProgram.startTransaction("ApplyTypesAndRedump");
        try {
            applyHeaders(semicolonHeaders, dtm);
            applyManifest(manifestFile, dtm);
        } finally {
            currentProgram.endTransaction(txId, true);
        }

        // Propagate updated parameter/type changes before dumping
        try {
            analyzeChanges(currentProgram);
        } catch (Exception ignored) {
        }

        Listing listing = currentProgram.getListing();
        FunctionManager funcManager = currentProgram.getFunctionManager();
        ReferenceManager refManager = currentProgram.getReferenceManager();
        ExternalManager extManager = currentProgram.getExternalManager();

        // 1. Dump Strings XREFs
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
                        ? (caller.getName(true) + "@0x" + caller.getEntryPoint().toString() + " (from 0x" + fromAddr.toString() + ")")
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

        // 2. Dump IAT Callers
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

            for (String libName : extManager.getExternalLibraryNames()) {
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
                        for (Reference ref : sym.getReferences()) {
                            Address fromAddr = ref.getFromAddress();
                            Function fn = funcManager.getFunctionContaining(fromAddr);
                            if (fn != null) {
                                if (fn.isThunk()) {
                                    thunkAddrs.add("0x" + fn.getEntryPoint().toString());
                                    ReferenceIterator thunkRefs = refManager.getReferencesTo(fn.getEntryPoint());
                                    while (thunkRefs.hasNext()) {
                                        Reference tr = thunkRefs.next();
                                        Function callerFn = funcManager.getFunctionContaining(tr.getFromAddress());
                                        callerSet.add(callerFn != null
                                            ? (callerFn.getName(true) + "@0x" + callerFn.getEntryPoint().toString() + " (0x" + tr.getFromAddress().toString() + ")")
                                            : ("0x" + tr.getFromAddress().toString()));
                                    }
                                } else {
                                    callerSet.add(fn.getName(true) + "@0x" + fn.getEntryPoint().toString() + " (0x" + fromAddr.toString() + ")");
                                }
                            } else {
                                thunkAddrs.add("0x" + fromAddr.toString());
                                ReferenceIterator iatRefs = refManager.getReferencesTo(fromAddr);
                                while (iatRefs.hasNext()) {
                                    Reference ir = iatRefs.next();
                                    Function callerFn = funcManager.getFunctionContaining(ir.getFromAddress());
                                    callerSet.add(callerFn != null
                                        ? (callerFn.getName(true) + "@0x" + callerFn.getEntryPoint().toString() + " (0x" + ir.getFromAddress().toString() + ")")
                                        : ("0x" + ir.getFromAddress().toString()));
                                }
                            }
                        }
                    }
                    String thunkStr = thunkAddrs.isEmpty()
                        ? (extAddr != null ? "0x" + extAddr.toString() : "N/A")
                        : String.join(", ", thunkAddrs);
                    String callersStr = callerSet.isEmpty() ? "_(no direct callers)_" : String.join(", ", callerSet);
                    mdOut.println("| `" + libName + "` | `" + symName + "` | `" + thunkStr + "` | " + callersStr + " |");
                    if (!firstJson) jsonOut.println(",");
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

        // 3. Decompile all functions with newly applied types & signatures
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
        Set<String> writtenFileNames = new LinkedHashSet<>();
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
            allCOut.println(" * Combined Typed Decompiled Functions for: " + currentProgram.getName());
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
                String fnName = fn.getName(true);
                long bodySize = fn.getBody().getNumAddresses();
                String cconv = fn.getCallingConventionName();
                String sig = fn.getPrototypeString(false, false);

                // Keep deterministic address-based filename so stale FUN_ files don't linger alongside renamed files
                String fileName = "FUN_" + entry.toString() + "_" + entry.toString() + ".c";
                writtenFileNames.add(fileName);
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
                            callerNames.add(c.getName(true) + "@0x" + c.getEntryPoint().toString());
                        }
                        fnOut.println("// Callers:  " + String.join(", ", callerNames));
                    }
                    if (!callees.isEmpty()) {
                        List<String> calleeNames = new ArrayList<>();
                        for (Function c : callees) {
                            calleeNames.add(c.getName(true) + "@0x" + c.getEntryPoint().toString());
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
                if (!firstFuncJson) indexJsonOut.println(",");
                firstFuncJson = false;
                indexJsonOut.print("  {\"address\": \"" + addrHex + "\", \"name\": \"" + escapeJson(fnName) + "\", \"size\": " + bodySize + ", \"calling_convention\": \"" + escapeJson(cconv) + "\", \"signature\": \"" + escapeJson(sig) + "\", \"file\": \"" + escapeJson(relPath) + "\"}");
            }
            indexJsonOut.println();
            indexJsonOut.println("]");
        } finally {
            decomp.dispose();
        }

        // Clean up any stale pre-rename .c files in decompDir not produced in this pass
        File[] existingFiles = decompDir.listFiles();
        if (existingFiles != null) {
            int pruned = 0;
            for (File ef : existingFiles) {
                if (ef.isFile() && ef.getName().endsWith(".c") && !writtenFileNames.contains(ef.getName())) {
                    if (ef.delete()) {
                        pruned++;
                    }
                }
            }
            if (pruned > 0) {
                println("[ApplyTypesAndRedump] Pruned " + pruned + " stale .c file(s) from decompiled/");
            }
        }

        // 4. Write SUMMARY.md
        File summaryFile = new File(outDir, "SUMMARY.md");
        try (PrintWriter sumOut = openUtf8Writer(summaryFile)) {
            sumOut.println("# Ghidra Headless Analysis Summary (Type-Feedback Re-Dump): `" + currentProgram.getName() + "`");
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
        }

        println("[ApplyTypesAndRedump] Completed! Typed & re-decompiled " + decompiledFuncs + " functions.");
    }
}
