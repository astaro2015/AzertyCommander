namespace AzertyCommander;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

        if (args.FirstOrDefault() is "--file-operation-helper" or "--file-operation-helper-test")
        {
            Environment.Exit(PrivilegedFileOperations.RunHelper(args, requireAdministrator: args[0] == "--file-operation-helper"));
            return;
        }

        if (args.Any(arg => string.Equals(arg, "--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            Environment.Exit(SelfTest.Run() ? 0 : 1);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }    
}
