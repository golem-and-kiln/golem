namespace Golem.Sync;

/// <summary>
/// Dynamically allocates 0% -> 100% progress budgets across transfer phases
/// (Sizing/Check -> ROM Transfer -> Bundle Packing -> Bundle Upload -> Handheld Install)
/// weighted by actual byte volume so bars glide smoothly without jumping or stalling.
/// </summary>
public sealed record TransferPhaseBudget(
    double CheckEnd,
    double RomStart,
    double RomEnd,
    double PackStart,
    double PackEnd,
    double SendStart,
    double SendEnd,
    double InstallStart)
{
    public double RomSpan => RomEnd - RomStart;
    public double PackSpan => PackEnd - PackStart;
    public double SendSpan => SendEnd - SendStart;
    public double InstallSpan => 100.0 - InstallStart;

    public double MapRom(double pct)
        => RomSpan <= 0.0 ? RomEnd : RomStart + (Math.Clamp(pct, 0.0, 100.0) / 100.0) * RomSpan;

    public double MapPack(double pct)
        => PackSpan <= 0.0 ? PackEnd : PackStart + (Math.Clamp(pct, 0.0, 100.0) / 100.0) * PackSpan;

    public double MapSend(double pct)
        => SendSpan <= 0.0 ? SendEnd : SendStart + (Math.Clamp(pct, 0.0, 100.0) / 100.0) * SendSpan;

    public static TransferPhaseBudget Compute(long romBytesToSend, long bundleRawBytes)
    {
        const double checkEnd = 2.0;
        const double usable = 100.0 - checkEnd;

        long safeRom = Math.Max(0L, romBytesToSend);
        long safeBundle = Math.Max(1_000_000L, bundleRawBytes);

        bool hasRom = safeRom > 0;
        double minRom = hasRom ? 2.0 : 0.0;
        const double minPack = 2.0;
        const double minSend = 3.0;
        const double minInstall = 2.0;
        double variablePool = usable - (minRom + minPack + minSend + minInstall);

        double romCost = hasRom ? Math.Max(safeRom, 1_000_000L) * 1.0 : 0.0;
        double packCost = safeBundle * 0.35;
        double sendCost = safeBundle * 1.0;
        double installCost = safeBundle * 0.15;
        double totalCost = Math.Max(1.0, romCost + packCost + sendCost + installCost);

        double romSpan = hasRom ? minRom + variablePool * (romCost / totalCost) : 0.0;
        double packSpan = minPack + variablePool * (packCost / totalCost);
        double sendSpan = minSend + variablePool * (sendCost / totalCost);

        double romStart = checkEnd;
        double romEnd = romStart + romSpan;
        double packStart = romEnd;
        double packEnd = packStart + packSpan;
        double sendStart = packEnd;
        double sendEnd = sendStart + sendSpan;

        return new TransferPhaseBudget(
            CheckEnd: checkEnd,
            RomStart: romStart,
            RomEnd: romEnd,
            PackStart: packStart,
            PackEnd: packEnd,
            SendStart: sendStart,
            SendEnd: sendEnd,
            InstallStart: sendEnd);
    }

    public static void RunSelfTest()
    {
        // 1. Native PC ~4 GB (no ROM upload, 4 GB bundle): Check 0->2%, Pack ~23-26%, Send ~60-66%, Install ~9-11%
        TransferPhaseBudget pc4Gb = Compute(romBytesToSend: 0, bundleRawBytes: 4L * 1024 * 1024 * 1024);
        if (Math.Abs(pc4Gb.RomSpan) > 0.001
            || pc4Gb.PackSpan is < 20.0 or > 28.0
            || pc4Gb.SendSpan is < 58.0 or > 70.0
            || pc4Gb.InstallStart is < 88.0 or > 94.0)
        {
            throw new InvalidOperationException(
                $"PC 4GB budget unexpected: rom={pc4Gb.RomSpan:0.0}%, pack={pc4Gb.PackSpan:0.0}%, send={pc4Gb.SendSpan:0.0}%, installStart={pc4Gb.InstallStart:0.0}%");
        }

        // 2. PS2 ~2 GB ROM + 25 MB port: ROM gets >75%, small port still gets visible pack >=2% & send >=3%
        TransferPhaseBudget ps2 = Compute(romBytesToSend: 2L * 1024 * 1024 * 1024, bundleRawBytes: 25L * 1024 * 1024);
        if (ps2.RomSpan < 75.0 || ps2.PackSpan < 2.0 || ps2.SendSpan < 3.0 || ps2.InstallSpan < 2.0)
        {
            throw new InvalidOperationException(
                $"PS2 ROM+port budget unexpected: rom={ps2.RomSpan:0.0}%, pack={ps2.PackSpan:0.0}%, send={ps2.SendSpan:0.0}%");
        }

        // 3. Monotonicity checks
        foreach (TransferPhaseBudget b in new[] { pc4Gb, ps2, Compute(0, 1024), Compute(50_000_000, 100_000_000) })
        {
            if (!(b.CheckEnd > 0.0
                && b.CheckEnd <= b.PackStart
                && b.PackStart < b.SendStart
                && b.SendStart < b.InstallStart
                && b.InstallStart < 100.0))
            {
                throw new InvalidOperationException("TransferPhaseBudget monotonicity violated.");
            }
        }

        Console.WriteLine("[self-test] TransferPhaseBudget dynamic sizing (OK)");
    }
}
