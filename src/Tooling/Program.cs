using System.Text;
using AutoGameAssistant.Contracts;
using AutoGameAssistant.Tooling;
using AutoGameAssistant.Tooling.Exec.Trace;

Console.OutputEncoding = Encoding.UTF8;
return Run(args);

static int Run(string[] args)
{
    if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
    {
        PrintHelp();
        return 0;
    }

    if (args.Contains("--deps"))
    {
        PrintDependencies();
        return 0;
    }

    string? path = ValueOf(args, "--tail") ?? ValueOf(args, "--review");
    if (path is null)
    {
        Console.Error.WriteLine("缺少 --tail <path> 或 --review <path>");
        return 64;
    }

    if (args.Contains("--review"))
    {
        Console.WriteLine("配置期依赖调用链:");
        foreach (string line in ReviewPipeline.Run(path))
        {
            Console.WriteLine("  " + line);
        }

        return 0;
    }

    var tail = new JsonlTraceTail(path);
    TailResult result = tail.ReadAll();
    int rendered = new CliTraceView().Render(result.Events);
    Console.WriteLine($"events={result.Events.Count} partial={result.PartialLines} invalid={result.InvalidLines} rendered={rendered}");
    return 0;
}

static string? ValueOf(string[] args, string flag)
{
    int index = Array.IndexOf(args, flag);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

static void PrintDependencies()
{
    Console.WriteLine($"依赖清单，共 {DependencyCatalog.Items.Count} 项");
    Console.WriteLine();
    Console.WriteLine($"{"ID",-24} {"进程",-10} {"阶段",-9} {"类型",-16} {"状态",-8} {"P0",-4} 安装来源");
    Console.WriteLine(new string('-', 118));
    foreach (DependencyDescriptor item in DependencyCatalog.Items)
    {
        Console.WriteLine(
            $"{item.Id,-24} {item.Process,-10} {item.Phase,-9} {item.Kind,-16} " +
            $"{item.Status,-8} {(item.P0 ? "是" : "否"),-4} {item.Install}");
    }
}

static void PrintHelp()
{
    Console.WriteLine("aga-tool - 配置期与审核期工具进程，不进 Core 发布产物");
    Console.WriteLine();
    Console.WriteLine("  --deps               列出全部依赖、进程归属、状态与安装来源");
    Console.WriteLine("  --tail <path>        只读消费 Core 写出的 JSONL trace");
    Console.WriteLine("  --review <path>      跑一遍配置期依赖调用链（全部为 stub）");
    Console.WriteLine("  --help               显示本帮助");
    Console.WriteLine();
    Console.WriteLine("示例:");
    Console.WriteLine("  aga --deps");
    Console.WriteLine("  aga --config config/game.example.json --trace build/trace.jsonl");
    Console.WriteLine("  aga-tool --review build/trace.jsonl");
}
