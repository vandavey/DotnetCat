using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using DotnetCat.Errors;
using DotnetCat.IO;
using DotnetCat.IO.Pipelines;
using DotnetCat.Network;
using DotnetCat.Shell;
using static DotnetCat.Utils.Constants;
using IndexedAlias = (int Index, string Alias);
using IndexedArg = (int Index, string Arg);
using IndexedFlag = (int Index, string Flag);

namespace DotnetCat.Utils;

/// <summary>
///  Command-line argument parser and validator.
/// </summary>
internal sealed partial class Parser
{
    private readonly List<int> _processedIndexes;  // Processed argument indexes

    private List<string> _argsList;                // Command-line argument list

    /// <summary>
    ///  Initialize the object.
    /// </summary>
    public Parser()
    {
        _processedIndexes = [];
        _argsList = [];

        CmdArgs = new CmdLineArgs();
    }

    /// <summary>
    ///  Initialize the object.
    /// </summary>
    public Parser(IEnumerable<string> args) : this() => Parse(args);

    /// <summary>
    ///  Parsed command-line arguments.
    /// </summary>
    public CmdLineArgs CmdArgs { get; }

    /// <summary>
    ///  Write the extended application usage information to the
    ///  standard console output stream and exit the application.
    /// </summary>
    [DoesNotReturn]
    public static void PrintHelp()
    {
        Console.WriteLine(GetHelpMsg());
        Environment.Exit(NO_ERROR_EXIT_CODE);
    }

    /// <summary>
    ///  Parse and validate all the arguments in
    ///  the given command-line argument collection.
    /// </summary>
    public CmdLineArgs Parse(IEnumerable<string> args)
    {
        _argsList = DefragArguments([.. args]);
        CmdArgs.Help = HelpFlagParsed();

        if (!CmdArgs.Help)
        {
            HandleMalformedArgs();
            ParseCharArgs();
            ParseFlagArgs();
            ParsePositionalArgs();
        }
        return CmdArgs;
    }

    /// <summary>
    ///  Defragment the given fragmented command-line arguments
    ///  so quoted strings are interpreted as single arguments.
    /// </summary>
    private static List<string> DefragArguments(List<string> args)
    {
        List<string> defraggedArgs = [];

        // Defragment the given arguments
        outerLoop: for (int i = 0; i < args.Count; i++)
        {
            bool begQuoted = args[i].StartsWithQuote();

            if (!begQuoted || (begQuoted && args[i].EndsWithQuote()))
            {
                defraggedArgs.Add(args[i]);
                continue outerLoop;
            }

            if (i == args.Count - 1)
            {
                defraggedArgs.Add(args[i]);
                break outerLoop;
            }

            // Locate terminating argument and parse the range
            for (int j = i + 1; j < args.Count; j++)
            {
                if (args[j].EndsWithQuote())
                {
                    string argStr = args[i..(j + 1)].Join(" ");

                    // Remove leading and trailing quotes
                    if (argStr.Length >= 2)
                    {
                        argStr = argStr[1..^1];
                    }

                    defraggedArgs.Add(argStr);
                    i = j;

                    continue outerLoop;
                }
            }
        }

        return defraggedArgs;
    }

    /// <summary>
    ///  Determine whether the given argument is a command-line flag alias
    ///  argument. Flag alias arguments begin with one dash (e.g., <c>-f</c>).
    /// </summary>
    private static bool IsAlias(string arg) => AliasRegex().IsMatch(arg);

    /// <summary>
    ///  Determine whether the argument in the given tuple is a command-line flag
    ///  alias argument. Flag alias arguments begin with one dash (e.g., <c>-f</c>).
    /// </summary>
    private static bool IsAlias(IndexedArg idxArg) => IsAlias(idxArg.Arg);

    /// <summary>
    ///  Determine whether the given argument is a command-line flag
    ///  argument. Flag arguments begin with two dashes (e.g., <c>--foo</c>).
    /// </summary>
    private static bool IsFlag(string arg) => FlagRegex().IsMatch(arg);

    /// <summary>
    ///  Determine whether the argument in the given tuple is a command-line
    ///  flag argument. Flag arguments begin with two dashes (e.g., <c>--foo</c>).
    /// </summary>
    private static bool IsFlag(IndexedArg idxArg) => IsFlag(idxArg.Arg);

    /// <summary>
    ///  Get the extended application usage information message.
    /// </summary>
    private static string GetHelpMsg()
    {
        string helpMsg = $"""
            DotnetCat ({APP_REPO_URL})
            {APP_USAGE}{SysInfo.Eol}
            Remote command shell application{SysInfo.Eol}
            Positional Arguments:
              TARGET                    Remote or local IPv4 address{SysInfo.Eol}
            Optional Arguments:
              -h/-?,   --help           Show this help message and exit
              -v,      --verbose        Enable verbose console output
              -l,      --listen         Listen for incoming connections
              -z,      --zero-io        Report connection status only
              -p PORT, --port PORT      Specify port to use for endpoint.
                                        (Default: 44444)
              -e EXEC, --exec EXEC      Executable process file path
              -o PATH, --output PATH    Receive file from remote host
              -s PATH, --send PATH      Send local file or folder
              -t DATA, --text DATA      Send string to remote host{SysInfo.Eol}
            Usage Examples:
              {EXE_NAME} --listen --exec {(SysInfo.IsLinux() ? "bash" : "powershell.exe")}
              {EXE_NAME} -v localhost -p 44444
              {EXE_NAME} -vs test.txt -p 2009 192.168.1.9{SysInfo.Eol}
            """;
        return helpMsg;
    }

    /// <summary>
    ///  Handle a parsing or validation error and exit.
    /// </summary>
    [DoesNotReturn]
    private static void HandleError(Except exType, [NotNull] string? arg)
    {
        Error.Handle(exType, arg, true);
    }

    /// <summary>
    ///  Handle a parsing or validation error and exit.
    /// </summary>
    [DoesNotReturn]
    private static void HandleError(Except exType, [NotNull] IEnumerable<string>? args)
    {
        HandleError(exType, args.Join(", "));
    }

    /// <summary>
    ///  Handle a parsing or validation error and
    ///  exit if a specific condition is true.
    /// </summary>
    private static void HandleErrorIf([DoesNotReturnIf(true)] bool condition,
                                      Except exType,
                                      [NotNull] string? arg,
                                      Exception? ex = default)
    {
        Error.HandleIf(condition, exType, arg, true, ex);
    }

    /// <summary>
    ///  Handle a parsing or validation error and
    ///  exit if a specific condition is true.
    /// </summary>
    private static void HandleErrorIf([DoesNotReturnIf(true)] bool condition,
                                      Except exType,
                                      [NotNull] IEnumerable<string>? args,
                                      Exception? ex = default)
    {
        HandleErrorIf(condition, exType, args.Join(", "), ex);
    }

    /// <summary>
    ///  Command-line flag alias argument regular expression.
    /// </summary>
    [GeneratedRegex(@"^-[?\w]+$")]
    private static partial Regex AliasRegex();

    /// <summary>
    ///  Command-line flag argument regular expression.
    /// </summary>
    [GeneratedRegex(@"^--\w+(-*\w*)*$")]
    private static partial Regex FlagRegex();

    /// <summary>
    ///  Command-line help flag or flag alias argument regular expression.
    /// </summary>
    [GeneratedRegex(@"^-(-help|\w*[?Hh]+\w*)$")]
    private static partial Regex HelpFlagRegex();

    /// <summary>
    ///  Determine whether any of the help flag (<c>-h</c>, <c>-?</c>, <c>--help</c>)
    ///  named arguments exist in the underlying command-line argument list.
    /// </summary>
    private bool HelpFlagParsed()
    {
        return _argsList.IsNullOrEmpty() || _argsList.Any(HelpFlagRegex().IsMatch);
    }

    /// <summary>
    ///  Handle malformed argument errors if any malformed arguments were parsed.
    /// </summary>
    private void HandleMalformedArgs()
    {
        HandleErrorIf(_argsList.Contains(ALIAS_PREFIX), Except.InvalidArgs, ALIAS_PREFIX);
        HandleErrorIf(_argsList.Contains(FLAG_PREFIX), Except.InvalidArgs, FLAG_PREFIX);
    }

    /// <summary>
    ///  Parse the named flag alias arguments in the underlying command-line
    ///  argument list. Flag alias arguments begin with one dash (e.g., <c>-f</c>).
    /// </summary>
    private void ParseCharArgs()
    {
        foreach (IndexedAlias idxAlias in _argsList.Enumerate(IsAlias))
        {
            foreach (char ch in idxAlias.Alias)
            {
                switch (ch)
                {
                    case OPT_ARG_PREFIX:
                        continue;
                    case LISTEN_FLAG_ALIAS:
                        ParseListen();
                        break;
                    case VERBOSE_FLAG_ALIAS:
                        ParseVerbose();
                        break;
                    case ZERO_IO_FLAG_ALIAS:
                        ParseZeroIo();
                        break;
                    case PORT_FLAG_ALIAS:
                        ParsePort(idxAlias);
                        break;
                    case EXEC_FLAG_ALIAS:
                        ParseExecutable(idxAlias);
                        break;
                    case TEXT_FLAG_ALIAS:
                        ParseTextPayload(idxAlias);
                        break;
                    case OUTPUT_FLAG_ALIAS:
                        ParseTransferPath(idxAlias, TransferOpt.Collect);
                        break;
                    case SEND_FLAG_ALIAS:
                        ParseTransferPath(idxAlias, TransferOpt.Transmit);
                        break;
                    default:
                        HandleError(Except.UnknownArgs, ALIAS_PREFIX + ch);
                        break;
                }
            }
            AddProcessedArg(idxAlias);
        }

        RemoveProcessedArgs();
    }

    /// <summary>
    ///  Parse the named flag arguments in the underlying command-line argument
    ///  list. Flag arguments begin with two dashes (e.g., <c>--foo</c>).
    /// </summary>
    private void ParseFlagArgs()
    {
        foreach (IndexedFlag idxFlag in _argsList.Enumerate(IsFlag))
        {
            switch (idxFlag.Flag)
            {
                case LISTEN_FLAG:
                    ParseListen();
                    break;
                case VERBOSE_FLAG:
                    ParseVerbose();
                    break;
                case ZERO_IO_FLAG:
                    ParseZeroIo();
                    break;
                case PORT_FLAG:
                    ParsePort(idxFlag);
                    break;
                case EXEC_FLAG:
                    ParseExecutable(idxFlag);
                    break;
                case TEXT_FLAG:
                    ParseTextPayload(idxFlag);
                    break;
                case OUTPUT_FLAG:
                    ParseTransferPath(idxFlag, TransferOpt.Collect);
                    break;
                case SEND_FLAG:
                    ParseTransferPath(idxFlag, TransferOpt.Transmit);
                    break;
                default:
                    HandleError(Except.UnknownArgs, idxFlag.Flag);
                    break;
            }
            AddProcessedArg(idxFlag);
        }

        RemoveProcessedArgs();
    }

    /// <summary>
    ///  Remove processed command-line arguments from the underlying argument list.
    /// </summary>
    private void RemoveProcessedArgs()
    {
        int delta = 0;
        _processedIndexes.Order().ForEach(i => _argsList.RemoveAt(i - delta++));
        _processedIndexes.Clear();
    }

    /// <summary>
    ///  Parse the positional arguments in the underlying command-line argument
    ///  list. Positional arguments do not begin with <c>-</c> or <c>--</c>.
    /// </summary>
    private void ParsePositionalArgs()
    {
        switch (_argsList.Count)
        {
            // Missing TARGET argument
            case 0:
                HandleErrorIf(!CmdArgs.Listen, Except.RequiredArgs, TARGET_ARG);
                break;

            // Validate TARGET argument
            case 1:
                HandleErrorIf(_argsList[0].StartsWith(OPT_ARG_PREFIX),
                              Except.UnknownArgs,
                              _argsList[0]);

                Exception? ex = null;

                // Parse the connection IPv4 address
                if (IPAddress.TryParse(_argsList[0], out IPAddress? addr))
                {
                    CmdArgs.Address = addr;
                }
                else  // Resolve the hostname
                {
                    CmdArgs.Address = Net.ResolveName(_argsList[0], out ex);
                }
                CmdArgs.HostName = _argsList[0];

                HandleErrorIf(CmdArgs.Address.Equals(IPAddress.None),
                              Except.HostNotFound,
                              _argsList[0],
                              ex);
                break;

            // Unexpected arguments parsed
            default:
                HandleErrorIf(_argsList[0].StartsWithValue(OPT_ARG_PREFIX),
                              Except.UnknownArgs,
                              _argsList);

                HandleError(Except.InvalidArgs, _argsList);
                break;
        }
    }

    /// <summary>
    ///  Determine whether the given index is a valid index of an
    ///  argument in the underlying command-line argument list.
    /// </summary>
    private bool ValidIndex(int index) => index >= 0 && index < _argsList.Count;

    /// <summary>
    ///  Parse the listen flag or flag alias in the underlying command-line argument list.
    /// </summary>
    private void ParseListen()
    {
        CmdArgs.Listen = true;
        CmdArgs.AddParsedType(ArgType.Listen);
    }

    /// <summary>
    ///  Parse the verbose flag or flag alias in
    ///  the underlying command-line argument list.
    /// </summary>
    private void ParseVerbose()
    {
        CmdArgs.Verbose = Error.Verbose = true;
        CmdArgs.AddParsedType(ArgType.Verbose);
    }

    /// <summary>
    ///  Parse the connection test (zero I/O) flag or flag
    ///  alias in the underlying command-line argument list.
    /// </summary>
    private void ParseZeroIo()
    {
        CmdArgs.PipeVariant = PipeType.Status;
        CmdArgs.AddParsedType(ArgType.ZeroIo);
    }

    /// <summary>
    ///  Parse and validate the network port number argument in the underlying
    ///  command-line argument list using the given flag or flag alias index.
    /// </summary>
    private void ParsePort(IndexedFlag idxFlag)
    {
        string portStr = NamedArgValue(idxFlag);

        if (!int.TryParse(portStr, out int port) || !Net.ValidPort(port))
        {
            HandleError(Except.InvalidPort, portStr);
        }
        CmdArgs.Port = port;

        CmdArgs.AddParsedType(ArgType.Port);
        AddProcessedValueArg(idxFlag);
    }

    /// <summary>
    ///  Parse and validate the executable path argument in the underlying
    ///  command-line argument list using the given flag or flag alias index.
    /// </summary>
    private void ParseExecutable(IndexedFlag idxFlag)
    {
        string exe = NamedArgValue(idxFlag);
        HandleErrorIf(!FileSys.ExistsOnPath(exe, out string? path), Except.ExePath, exe);

        CmdArgs.ExePath = path;
        CmdArgs.PipeVariant = PipeType.Process;

        CmdArgs.AddParsedType(ArgType.Exec);
        AddProcessedValueArg(idxFlag);
    }

    /// <summary>
    ///  Parse and validate the transfer file path argument in the underlying
    ///  command-line argument list using the given flag or flag alias index.
    /// </summary>
    private void ParseTransferPath(IndexedFlag idxFlag, TransferOpt transfer)
    {
        ThrowIf.UndefinedOrDefault(transfer);

        string? path = FileSys.ResolvePath(NamedArgValue(idxFlag));
        HandleErrorIf(path.IsNullOrEmpty(), Except.EmptyPath, idxFlag.Flag);

        string? parentPath = FileSys.ParentPath(path);

        // Parent path must exist for both collection and transmission
        if (parentPath.IsNullOrEmpty() || !FileSys.DirectoryExists(parentPath))
        {
            HandleError(Except.DirectoryPath, parentPath);
        }

        // File must exist to be transmitted
        if (!FileSys.FileExists(path) && transfer is TransferOpt.Transmit)
        {
            HandleError(Except.FilePath, path);
        }

        CmdArgs.FilePath = path;
        CmdArgs.PipeVariant = PipeType.File;

        CmdArgs.TransOpt = transfer;
        ArgType argType = transfer is TransferOpt.Collect ? ArgType.Output : ArgType.Send;

        CmdArgs.AddParsedType(argType);
        AddProcessedValueArg(idxFlag);
    }

    /// <summary>
    ///  Parse and validate the arbitrary payload argument in the underlying
    ///  command-line argument list using the given flag or flag alias index.
    /// </summary>
    private void ParseTextPayload(IndexedFlag idxFlag)
    {
        string data = NamedArgValue(idxFlag);
        HandleErrorIf(data.IsNullOrEmpty(), Except.Payload, idxFlag.Flag);

        CmdArgs.Payload = data;
        CmdArgs.PipeVariant = PipeType.Text;

        CmdArgs.AddParsedType(ArgType.Text);
        AddProcessedValueArg(idxFlag);
    }

    /// <summary>
    ///  Get the value of a named argument from the underlying command-line
    ///  argument list using the given flag or flag alias index.
    /// </summary>
    private string NamedArgValue(IndexedFlag idxFlag)
    {
        HandleErrorIf(!ValidIndex(idxFlag.Index + 1), Except.NamedArgs, idxFlag.Flag);
        return _argsList[idxFlag.Index + 1];
    }

    /// <summary>
    ///  Mark the command-line argument at the given index as processed.
    /// </summary>
    private void AddProcessedArg(IndexedArg idxArg, int offset = 0)
    {
        _processedIndexes.Add(ThrowIf.Negative(idxArg.Index) + ThrowIf.Negative(offset));
    }

    /// <summary>
    ///  Mark the command-line flag or flag alias value argument
    ///  immediately after the given index as processed.
    /// </summary>
    /// <remarks>
    ///  The command-line flag or flag alias will not be marked
    ///  as processed, only its corresponding value argument.
    /// </remarks>
    private void AddProcessedValueArg(IndexedFlag idxFlag) => AddProcessedArg(idxFlag, 1);
}
