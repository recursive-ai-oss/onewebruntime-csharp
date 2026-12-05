namespace RecursiveAI.OneWebRuntime.IdlGen;

/// <summary>Entry point of the Web IDL tool.</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        System.Console.Error.WriteLine("idlgen: no command given (arguments: " + args.Length + ")");
        return 2;
    }
}
