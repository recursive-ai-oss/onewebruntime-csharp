using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>
/// Types a library computes from a type parameter (Chart.js's shape): an entry of a registry chosen by the parameter, a mapped type indexed by it,
/// an interface that extends a mapped alias, and the deep-partial wrapper. Each maps to one record with the members of every alternative.
/// </summary>
public sealed class ComputedTypeTests
{
    private const string Dts = @"
export type DeepPartial<T> = T extends Function ? T : T extends Array<infer U> ? Array<DeepPartial<U>> : T extends object ? { [P in keyof T]?: DeepPartial<T[P]> } : T | undefined;
export type Scriptable<T, C> = T | ((ctx: C) => T | undefined);
export type ScriptableAndArrayOptions<T, C> = { [P in keyof T]: readonly T[P][] | Scriptable<T[P], C> };
export interface Ctx { index: number }
export interface CommonOptions { backgroundColor: string; borderWidth: number }
export interface BarDataset extends ScriptableAndArrayOptions<CommonOptions, Ctx> { barPercentage: number }
export interface LineDataset extends ScriptableAndArrayOptions<Omit<CommonOptions, 'borderWidth'>, Ctx> { tension: number }
export interface Registry {
  bar: { datasetOptions: BarDataset; chartOptions: { indexAxis: string }; dflt: number };
  line: { datasetOptions: LineDataset; chartOptions: { showLine: boolean }; dflt: number | null };
  odd: { datasetOptions: LineDataset; chartOptions: unknown; dflt: number };
}
export type ChartType = keyof Registry;
export type ChartDataset<T extends ChartType = ChartType, D = number[]> =
  DeepPartial<{ [k in ChartType]: { type: k } & Registry[k]['datasetOptions'] }[T]> & { type?: T; data: D };
export interface ChartData<T extends ChartType = ChartType, D = number[]> { labels?: string[]; datasets: ChartDataset<T, D>[] }
export type ChartOptions<T extends ChartType = ChartType> = DeepPartial<{ responsive: boolean; onClick(event: string, index: number): void } & Registry[T]['chartOptions']>;
export interface ChartConfiguration<T extends ChartType = ChartType, D = number[]> { type: T; data: ChartData<T, D>; options?: ChartOptions<T>; }
export declare class Chart<T extends ChartType = ChartType, D = number[]> {
  constructor(item: HTMLCanvasElement, config: ChartConfiguration<T, D>);
  data: ChartData<T, D>;
  update(): void;
  destroy(): void;
}";

    private static string Generate()
    {
        var p = new TestPackage().Package("pkg", Dts, null);
        p.Generate("pkg", out string source);
        var diags = Compilation.Compile(new[] { source }, out _);
        Assert.True(diags.Count == 0, string.Join("\n", diags.Take(5).Select(d => d.ToString())) + "\n" + source);
        return source;
    }

    [Fact]
    public void The_options_and_datasets_of_a_chart_configuration_are_typed_records_with_the_members_of_every_chart_type()
    {
        string s = Generate();
        // Datasets: the members of the bar and line datasets, each wrapped by the mapped alias (an array, a value or a function of the context).
        Assert.Contains("BarPercentage", s);
        Assert.Contains("Tension", s);
        Assert.Contains("BackgroundColor", s);
        Assert.Contains("global::System.Func<Ctx, ", s);
        // Options: the members of every chart type's options and the common ones; a callback member is a delegate property.
        Assert.Contains("IndexAxis", s);
        Assert.Contains("ShowLine", s);
        Assert.Contains("Responsive", s);
        Assert.Contains("global::System.Action<string, double>? OnClick", s);
        // Nothing of the basics falls back to a script value.
        Assert.DoesNotContain("IReadOnlyList<global::RecursiveAI.OneEcma.JsValue> Datasets", s);
        Assert.DoesNotContain("JsValue Options", s);
        Assert.DoesNotContain("JsValue? Options", s);
    }

    [Fact]
    public void A_union_that_contains_a_union_is_one_flat_union_so_a_plain_value_converts_to_it()
    {
        string s = Generate();
        Assert.DoesNotContain("Union<global::RecursiveAI.OneWebRuntime.Union<", s);
        Assert.DoesNotContain("Union<Union<", s);
    }
}
