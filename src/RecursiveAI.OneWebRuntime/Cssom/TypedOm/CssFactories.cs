namespace RecursiveAI.OneWebRuntime.Cssom;

public static partial class CSS
{
    // CSS Typed OM §4.3.5: each factory returns a new CSSUnitValue whose unit is the method's own name, in lower case.
    /// <summary>Implements <c>CSS.number(value)</c> (CSS Typed OM §4.3.5): a <c>number</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Number(double value) => new(value, "number");

    /// <summary>Implements <c>CSS.percent(value)</c> (CSS Typed OM §4.3.5): a <c>percent</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Percent(double value) => new(value, "percent");

    /// <summary>Implements <c>CSS.cap(value)</c> (CSS Typed OM §4.3.5): a <c>cap</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Cap(double value) => new(value, "cap");

    /// <summary>Implements <c>CSS.ch(value)</c> (CSS Typed OM §4.3.5): a <c>ch</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Ch(double value) => new(value, "ch");

    /// <summary>Implements <c>CSS.em(value)</c> (CSS Typed OM §4.3.5): a <c>em</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Em(double value) => new(value, "em");

    /// <summary>Implements <c>CSS.ex(value)</c> (CSS Typed OM §4.3.5): a <c>ex</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Ex(double value) => new(value, "ex");

    /// <summary>Implements <c>CSS.ic(value)</c> (CSS Typed OM §4.3.5): a <c>ic</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Ic(double value) => new(value, "ic");

    /// <summary>Implements <c>CSS.lh(value)</c> (CSS Typed OM §4.3.5): a <c>lh</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Lh(double value) => new(value, "lh");

    /// <summary>Implements <c>CSS.rcap(value)</c> (CSS Typed OM §4.3.5): a <c>rcap</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Rcap(double value) => new(value, "rcap");

    /// <summary>Implements <c>CSS.rch(value)</c> (CSS Typed OM §4.3.5): a <c>rch</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Rch(double value) => new(value, "rch");

    /// <summary>Implements <c>CSS.rem(value)</c> (CSS Typed OM §4.3.5): a <c>rem</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Rem(double value) => new(value, "rem");

    /// <summary>Implements <c>CSS.rex(value)</c> (CSS Typed OM §4.3.5): a <c>rex</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Rex(double value) => new(value, "rex");

    /// <summary>Implements <c>CSS.ric(value)</c> (CSS Typed OM §4.3.5): a <c>ric</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Ric(double value) => new(value, "ric");

    /// <summary>Implements <c>CSS.rlh(value)</c> (CSS Typed OM §4.3.5): a <c>rlh</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Rlh(double value) => new(value, "rlh");

    /// <summary>Implements <c>CSS.vw(value)</c> (CSS Typed OM §4.3.5): a <c>vw</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Vw(double value) => new(value, "vw");

    /// <summary>Implements <c>CSS.vh(value)</c> (CSS Typed OM §4.3.5): a <c>vh</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Vh(double value) => new(value, "vh");

    /// <summary>Implements <c>CSS.vi(value)</c> (CSS Typed OM §4.3.5): a <c>vi</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Vi(double value) => new(value, "vi");

    /// <summary>Implements <c>CSS.vb(value)</c> (CSS Typed OM §4.3.5): a <c>vb</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Vb(double value) => new(value, "vb");

    /// <summary>Implements <c>CSS.vmin(value)</c> (CSS Typed OM §4.3.5): a <c>vmin</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Vmin(double value) => new(value, "vmin");

    /// <summary>Implements <c>CSS.vmax(value)</c> (CSS Typed OM §4.3.5): a <c>vmax</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Vmax(double value) => new(value, "vmax");

    /// <summary>Implements <c>CSS.svw(value)</c> (CSS Typed OM §4.3.5): a <c>svw</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Svw(double value) => new(value, "svw");

    /// <summary>Implements <c>CSS.svh(value)</c> (CSS Typed OM §4.3.5): a <c>svh</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Svh(double value) => new(value, "svh");

    /// <summary>Implements <c>CSS.svi(value)</c> (CSS Typed OM §4.3.5): a <c>svi</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Svi(double value) => new(value, "svi");

    /// <summary>Implements <c>CSS.svb(value)</c> (CSS Typed OM §4.3.5): a <c>svb</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Svb(double value) => new(value, "svb");

    /// <summary>Implements <c>CSS.svmin(value)</c> (CSS Typed OM §4.3.5): a <c>svmin</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Svmin(double value) => new(value, "svmin");

    /// <summary>Implements <c>CSS.svmax(value)</c> (CSS Typed OM §4.3.5): a <c>svmax</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Svmax(double value) => new(value, "svmax");

    /// <summary>Implements <c>CSS.lvw(value)</c> (CSS Typed OM §4.3.5): a <c>lvw</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Lvw(double value) => new(value, "lvw");

    /// <summary>Implements <c>CSS.lvh(value)</c> (CSS Typed OM §4.3.5): a <c>lvh</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Lvh(double value) => new(value, "lvh");

    /// <summary>Implements <c>CSS.lvi(value)</c> (CSS Typed OM §4.3.5): a <c>lvi</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Lvi(double value) => new(value, "lvi");

    /// <summary>Implements <c>CSS.lvb(value)</c> (CSS Typed OM §4.3.5): a <c>lvb</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Lvb(double value) => new(value, "lvb");

    /// <summary>Implements <c>CSS.lvmin(value)</c> (CSS Typed OM §4.3.5): a <c>lvmin</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Lvmin(double value) => new(value, "lvmin");

    /// <summary>Implements <c>CSS.lvmax(value)</c> (CSS Typed OM §4.3.5): a <c>lvmax</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Lvmax(double value) => new(value, "lvmax");

    /// <summary>Implements <c>CSS.dvw(value)</c> (CSS Typed OM §4.3.5): a <c>dvw</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Dvw(double value) => new(value, "dvw");

    /// <summary>Implements <c>CSS.dvh(value)</c> (CSS Typed OM §4.3.5): a <c>dvh</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Dvh(double value) => new(value, "dvh");

    /// <summary>Implements <c>CSS.dvi(value)</c> (CSS Typed OM §4.3.5): a <c>dvi</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Dvi(double value) => new(value, "dvi");

    /// <summary>Implements <c>CSS.dvb(value)</c> (CSS Typed OM §4.3.5): a <c>dvb</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Dvb(double value) => new(value, "dvb");

    /// <summary>Implements <c>CSS.dvmin(value)</c> (CSS Typed OM §4.3.5): a <c>dvmin</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Dvmin(double value) => new(value, "dvmin");

    /// <summary>Implements <c>CSS.dvmax(value)</c> (CSS Typed OM §4.3.5): a <c>dvmax</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Dvmax(double value) => new(value, "dvmax");

    /// <summary>Implements <c>CSS.cqw(value)</c> (CSS Typed OM §4.3.5): a <c>cqw</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Cqw(double value) => new(value, "cqw");

    /// <summary>Implements <c>CSS.cqh(value)</c> (CSS Typed OM §4.3.5): a <c>cqh</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Cqh(double value) => new(value, "cqh");

    /// <summary>Implements <c>CSS.cqi(value)</c> (CSS Typed OM §4.3.5): a <c>cqi</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Cqi(double value) => new(value, "cqi");

    /// <summary>Implements <c>CSS.cqb(value)</c> (CSS Typed OM §4.3.5): a <c>cqb</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Cqb(double value) => new(value, "cqb");

    /// <summary>Implements <c>CSS.cqmin(value)</c> (CSS Typed OM §4.3.5): a <c>cqmin</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Cqmin(double value) => new(value, "cqmin");

    /// <summary>Implements <c>CSS.cqmax(value)</c> (CSS Typed OM §4.3.5): a <c>cqmax</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Cqmax(double value) => new(value, "cqmax");

    /// <summary>Implements <c>CSS.cm(value)</c> (CSS Typed OM §4.3.5): a <c>cm</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Cm(double value) => new(value, "cm");

    /// <summary>Implements <c>CSS.mm(value)</c> (CSS Typed OM §4.3.5): a <c>mm</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Mm(double value) => new(value, "mm");

    /// <summary>Implements <c>CSS.Q(value)</c> (CSS Typed OM §4.3.5): a <c>q</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Q(double value) => new(value, "q");

    /// <summary>Implements <c>CSS.in(value)</c> (CSS Typed OM §4.3.5): a <c>in</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue In(double value) => new(value, "in");

    /// <summary>Implements <c>CSS.pt(value)</c> (CSS Typed OM §4.3.5): a <c>pt</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Pt(double value) => new(value, "pt");

    /// <summary>Implements <c>CSS.pc(value)</c> (CSS Typed OM §4.3.5): a <c>pc</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Pc(double value) => new(value, "pc");

    /// <summary>Implements <c>CSS.px(value)</c> (CSS Typed OM §4.3.5): a <c>px</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Px(double value) => new(value, "px");

    /// <summary>Implements <c>CSS.deg(value)</c> (CSS Typed OM §4.3.5): a <c>deg</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Deg(double value) => new(value, "deg");

    /// <summary>Implements <c>CSS.grad(value)</c> (CSS Typed OM §4.3.5): a <c>grad</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Grad(double value) => new(value, "grad");

    /// <summary>Implements <c>CSS.rad(value)</c> (CSS Typed OM §4.3.5): a <c>rad</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Rad(double value) => new(value, "rad");

    /// <summary>Implements <c>CSS.turn(value)</c> (CSS Typed OM §4.3.5): a <c>turn</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Turn(double value) => new(value, "turn");

    /// <summary>Implements <c>CSS.s(value)</c> (CSS Typed OM §4.3.5): a <c>s</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue S(double value) => new(value, "s");

    /// <summary>Implements <c>CSS.ms(value)</c> (CSS Typed OM §4.3.5): a <c>ms</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Ms(double value) => new(value, "ms");

    /// <summary>Implements <c>CSS.Hz(value)</c> (CSS Typed OM §4.3.5): a <c>hz</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Hz(double value) => new(value, "hz");

    /// <summary>Implements <c>CSS.kHz(value)</c> (CSS Typed OM §4.3.5): a <c>khz</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue KHz(double value) => new(value, "khz");

    /// <summary>Implements <c>CSS.dpi(value)</c> (CSS Typed OM §4.3.5): a <c>dpi</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Dpi(double value) => new(value, "dpi");

    /// <summary>Implements <c>CSS.dpcm(value)</c> (CSS Typed OM §4.3.5): a <c>dpcm</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Dpcm(double value) => new(value, "dpcm");

    /// <summary>Implements <c>CSS.dppx(value)</c> (CSS Typed OM §4.3.5): a <c>dppx</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Dppx(double value) => new(value, "dppx");

    /// <summary>Implements <c>CSS.fr(value)</c> (CSS Typed OM §4.3.5): a <c>fr</c> unit value.</summary>
    /// <param name="value">The number.</param>
    public static partial CSSUnitValue Fr(double value) => new(value, "fr");
}
