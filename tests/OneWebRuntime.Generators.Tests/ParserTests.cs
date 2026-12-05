using System.Linq;
using RecursiveAI.OneWebRuntime.Generators.TypeScript;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

public sealed class ParserTests
{
    private static readonly string[] s_refs = { "types:node", "path:./a.d.ts" };

    private static SourceFile Parse(string text) => Parser.ParseFile("/t/x.d.ts", text);

    [Theory]
    // Declarations (TypeScript handbook: declaration files).
    [InlineData("declare const x: number;")]
    [InlineData("declare const a: string, b: number;")]
    [InlineData("declare let y: string | undefined\ndeclare var z: any")]
    [InlineData("export declare function f<T extends object = {}>(a: T, b?: number, ...rest: string[]): asserts a is T;")]
    [InlineData("declare function g(this: Window, x: number): x is 5;\ndeclare function g(x: string): void;")]
    [InlineData("export default function (): void;")]
    [InlineData("export default class extends Base<string> {}")]
    [InlineData("declare abstract class A<T = string> extends B<T> implements C, D { protected constructor(x: T); abstract m(): void; static readonly s: number; private p; get v(): T; set v(x: T); [key: string]: any; static { } }")]
    [InlineData("interface I<in out T> extends J<T>, K { readonly a: string; b?: number; c(): void; d?(x: T): T; new (x: number): I<T>; (x: string): number; <U>(u: U): U; [i: number]: T; get g(): string; set g(v: string); [Symbol.iterator](): Iterator<T>; 'quoted-key': 1; 42: true }")]
    [InlineData("interface I { a: string }\ninterface I { b: number }")]
    [InlineData("declare enum E { A, B = 2, C = 'c', D = A | B, E = 1 << 2, F = -1, 'G H' = 3 }\ndeclare const enum CE { X }")]
    // Modules.
    [InlineData("import a from 'a'; import * as b from 'b'; import { c, d as e, type f } from 'c'; import type { G } from 'g'; import 'side'; import h, { i } from 'h'; import j = require('j'); import k = a.b.c;")]
    [InlineData("export { a, b as c } from 'm'; export * from 'n'; export * as ns from 'o'; export type { T } from 'p'; export type * from 'q'; export { type U };")]
    [InlineData("export = Foo;\nexport as namespace Foo;")]
    [InlineData("import data from './d.json' with { type: 'json' };")]
    [InlineData("declare module 'x' { export const a: number; }\ndeclare module 'y';\ndeclare module 'z/*' { }")]
    [InlineData("declare global { interface Window { foo: string } var bar: number; }\nexport {};")]
    [InlineData("declare namespace A.B.C { const d: number; namespace E { function f(): void } }")]
    [InlineData("/// <reference types=\"node\" />\n/// <reference path=\"./x.d.ts\" />\ndeclare const q: 1;")]
    // Types.
    [InlineData("type U = 'a' | 'b' | 1 | -2 | true | 10n | `x-${string}` | null;")]
    [InlineData("type T = [a: string, b?: number, ...rest: boolean[]] | readonly [x: 1] | readonly string[];")]
    [InlineData("type F = (a: number, b?: string) => void; type G = new (...args: any[]) => object; type H = abstract new () => X; type I = <T>(x: T) => T; type J = (this: void) => unknown;")]
    [InlineData("type P = (A | B)[]; type Q = (() => void)[]; type R = ({ a: 1 } | null)[]; type S = (typeof x)[number];")]
    [InlineData("type K = keyof typeof obj; type L = unique symbol; type M = T[K]['x'][number];")]
    [InlineData("type C = T extends string ? 'str' : T extends number ? 'num' : never;")]
    [InlineData("type C = T extends [infer H extends string, ...infer R] ? H : never; type D = X extends infer U extends string ? U : never;")]
    [InlineData("type M = { readonly [K in keyof T]?: T[K] }; type N = { -readonly [K in keyof T]-?: T[K] }; type O = { [K in keyof T as `get${Capitalize<K & string>}`]: () => T[K] }; type P = { +readonly [K in 'a' | 'b']+?: number };")]
    [InlineData("type X = import('x').Y<string>; type Z = typeof import('./z'); type W = import('w', { with: { 'resolution-mode': 'import' } }).V;")]
    [InlineData("type A = typeof a.b.c;")]
    [InlineData("type Fn = { (x: number): string; prop: number };")]
    [InlineData("declare function f(): this is string;")]
    [InlineData("declare class C { m(): this; p: this; }")]
    [InlineData("declare const x: { a: 1 } & { b: 2 } & (C | D);")]
    [InlineData("type T = | A | B; type U = & C & D;")]
    [InlineData("export declare const t: typeof import('./x').default;")]
    public void Handbook_syntax_parses_without_errors(string text)
    {
        var f = Parse(text);
        Assert.Empty(f.Errors);
    }

    [Fact]
    public void Interface_members_keep_kinds_modifiers_and_types()
    {
        var f = Parse("interface I { readonly a: string; b?: number; c(x: number): void; new (x: number): I; [k: string]: any; }");
        var i = (InterfaceDeclaration)f.Statements.Single();
        Assert.Equal(new[] { MemberKind.Property, MemberKind.Property, MemberKind.Method, MemberKind.ConstructSignature, MemberKind.Index }, i.Members.Select(m => m.Kind));
        Assert.True(i.Members[0].ReadOnly);
        Assert.True(i.Members[1].Optional);
        Assert.Equal("x", i.Members[2].Parameters[0].Name);
    }

    [Fact]
    public void A_function_type_and_a_parenthesised_union_are_told_apart()
    {
        var f = Parse("type A = (a: string) => void; type B = (string | number)[]; type C = () => void; type D = (x) => x;");
        Assert.Empty(f.Errors);
        var types = f.Statements.Cast<TypeAliasDeclaration>().ToList();
        Assert.IsType<FunctionType>(types[0].Type);
        var arr = Assert.IsType<ArrayType>(types[1].Type);
        Assert.IsType<UnionType>(arr.Element);
        Assert.IsType<FunctionType>(types[2].Type);
    }

    [Fact]
    public void A_conditional_type_nests_to_the_right_and_keeps_infer_constraints()
    {
        var f = Parse("type C<T> = T extends string ? 1 : T extends number ? 2 : 3; type D<T> = T extends [infer H extends string] ? H : never;");
        var c = (ConditionalType)((TypeAliasDeclaration)f.Statements[0]).Type;
        Assert.IsType<ConditionalType>(c.False);
        var d = (ConditionalType)((TypeAliasDeclaration)f.Statements[1]).Type;
        var tuple = (TupleType)d.Extends;
        Assert.NotNull(((InferType)tuple.Elements[0].Type).Constraint);
    }

    [Fact]
    public void Module_syntax_marks_a_file_as_a_module_and_scripts_are_not()
    {
        Assert.True(Parse("export declare const a: 1;").IsModule);
        Assert.True(Parse("import x from 'y';").IsModule);
        Assert.False(Parse("declare const a: 1; declare module 'm' { export const b: 2 }").IsModule);
    }

    [Fact]
    public void References_are_collected_from_triple_slash_directives()
    {
        var f = Parse("/// <reference types=\"node\" />\n/// <reference path=\"./a.d.ts\" />\nexport {};");
        Assert.Equal(s_refs, f.References.Select(r => r.Kind + ":" + r.Value));
    }

    [Fact]
    public void JSDoc_is_attached_to_the_next_declaration_and_member()
    {
        var f = Parse("/** A class. */\nexport declare class A {\n    /** A property. */\n    p: number;\n}");
        var c = (ClassDeclaration)f.Statements.Single();
        Assert.Contains("A class.", c.Doc);
        Assert.Contains("A property.", c.Members[0].Doc);
    }

    [Theory]
    [InlineData("declare const x: ;")]
    [InlineData("interface I { a: string")]
    [InlineData("type T = 'unterminated;")]
    [InlineData("declare class { }}")]
    [InlineData("/* unterminated")]
    [InlineData("type T = `unterminated")]
    public void Syntax_errors_are_reported_not_thrown(string text)
    {
        var f = Parse(text);
        Assert.NotEmpty(f.Errors);
        Assert.All(f.Errors, e => Assert.StartsWith("/t/x.d.ts:", e));
    }

    [Fact]
    public void Hostile_nesting_ends_in_an_error_not_a_stack_overflow()
    {
        string deep = "type T = " + new string('(', 50000) + "string" + new string(')', 50000) + ";";
        Assert.NotEmpty(Parse(deep).Errors);
        string deepObject = "type T = " + string.Concat(Enumerable.Repeat("{ a: ", 20000)) + "1" + new string('}', 20000) + ";";
        Assert.NotEmpty(Parse(deepObject).Errors);
        string deepNs = string.Concat(Enumerable.Repeat("declare namespace A { ", 20000));
        Assert.NotEmpty(Parse(deepNs).Errors);
        string deepHeritage = "declare class C extends " + new string('(', 50000) + "B" + new string(')', 50000) + " {}";
        Assert.NotEmpty(Parse(deepHeritage).Errors);
        string manyUnions = "type T = " + string.Join(" | ", Enumerable.Repeat("1", 200000)) + ";";
        Assert.Empty(Parse(manyUnions).Errors);
    }

    [Fact]
    public void Mutated_declarations_never_throw_or_hang()
    {
        // A seeded smoke test over single-byte mutations and truncations of a representative file. The contract is that Parse returns.
        string seed = "/** d */ export declare class A<T extends B = C> extends D<T> implements E { static x: 'a' | 'b'; m<U>(a: U, ...r: T[]): Promise<U>; get g(): string; [k: string]: any }\n"
            + "export type M<T> = { readonly [K in keyof T as `x${string & K}`]?: T[K] extends infer U extends string ? U : never };\n"
            + "declare module 'm' { export * from './x'; export { a as b }; } declare global { interface W { a: 1 } } export = A;";
        var rng = new System.Random(12345);
        string alphabet = "{}()[]<>:;,.|&?=*'\"`$\\/ \nabz0";
        for (int i = 0; i < 4000; i++)
        {
            var chars = seed.ToCharArray();
            int edits = 1 + rng.Next(3);
            for (int e = 0; e < edits; e++) chars[rng.Next(chars.Length)] = alphabet[rng.Next(alphabet.Length)];
            string text = new string(chars);
            if (i % 5 == 0) text = text.Substring(0, rng.Next(text.Length));
            var f = Parse(text);
            Assert.NotNull(f);
        }
    }
}
