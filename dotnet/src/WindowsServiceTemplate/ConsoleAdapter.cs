using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml.Linq;

// Interactive console helper: public methods of registered objects become console commands.
// Supports one-shot invocation (commandline args) and an interactive loop with a terminal-like
// line editor (cursor movement, HOME/END, DEL, BACKSPACE, editing within the line), F1 help,
// TAB completion and command history. With redirected streams, a registered pass-through keyword
// degrades the adapter to a pure stdin/stdout proxy. Only depends on 'Newtonsoft.Json'.

namespace TemplateNamespace {

  /// <summary>
  /// Exposes the public instance methods of registered objects as console commands.
  /// Syntax: 'CommandName value1 value2' (positional) or 'CommandName param1=value1 param2=value2' (named).
  /// Complex parameters can be passed as JSON.
  /// </summary>
  public class ConsoleAdapter {

    private readonly Dictionary<string, ConsoleCommand> _Commands = new Dictionary<string, ConsoleCommand>(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _History = new List<string>();
    private readonly Dictionary<Assembly, XDocument> _XmlDocumentations = new Dictionary<Assembly, XDocument>();

    private string _Title = null;
    private string _Prompt = "> ";
    private bool _ExitRequested = false;

    private string _PassThroughKeyword = null;
    private Action<string, TextReader, TextWriter> _PassThroughHandler = null;

    private int _LineStartLeft = 0;
    private int _LineStartTop = 0;
    private int _RenderedLength = 0;

    /// <summary>
    /// Creates a new adapter (the built-in commands 'help' and 'exit' are always available).
    /// </summary>
    public ConsoleAdapter() {
    }

    /// <summary>
    /// The title which is printed when the interactive loop starts.
    /// </summary>
    public string Title {
      get {
        return _Title;
      }
      set {
        _Title = value;
      }
    }

    /// <summary>
    /// The prompt of the interactive loop.
    /// </summary>
    public string Prompt {
      get {
        return _Prompt;
      }
      set {
        _Prompt = value;
      }
    }

    /// <summary>
    /// Returns true, if the process has an interactive console (no redirected input or output).
    /// </summary>
    public static bool IsConsoleInteractive() {

      if (!Environment.UserInteractive) {
        return false;
      }

      return (!Console.IsInputRedirected && !Console.IsOutputRedirected);
    }

    #region " Registration "

    /// <summary>
    /// Registers all public instance methods (declared by the target's type) as commands.
    /// An optional prefix is prepended to the command names.
    /// </summary>
    public void RegisterInvokationTarget(object target, string commandPrefix = null) {

      if (target == null) {
        throw new ArgumentNullException(nameof(target));
      }

      if (commandPrefix == null) {
        commandPrefix = string.Empty;
      }

      MethodInfo[] methods = target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

      foreach (MethodInfo method in methods) {

        if (method.IsSpecialName || method.IsGenericMethodDefinition) {
          continue;
        }

        string commandName = commandPrefix + method.Name;

        if (_Commands.ContainsKey(commandName) || IsBuiltInCommand(commandName)) {
          throw new InvalidOperationException("A command named '" + commandName + "' is already registered.");
        }

        ConsoleCommand command = new ConsoleCommand();
        command.Name = commandName;
        command.Target = target;
        command.Method = method;
        command.Summary = this.GetXmlDocumentation(method, "summary", null);

        _Commands.Add(commandName, command);
      }

    }

    /// <summary>
    /// Registers a keyword which degrades the adapter to a pure stdin/stdout proxy (e.g. 'UJMW?' for the coexistence
    /// with 'UJMW.CommandLineFacade'). The keyword is only honored while the adapter runs on redirected streams and
    /// has not written anything yet: it must exactly match (case-sensitive) the first word of the raw first line,
    /// before any tokenizing, help, history or 'Unknown command' handling. The complete line is handed over to the
    /// handler together with the raw input reader and output writer (e.g. 'Console.In' / 'Console.Out'). From then on,
    /// the adapter neither reads nor writes anything; when the handler returns, the console loop ends.
    /// The one-shot invocation via commandline args is NOT covered (this has to be decided in the hosting 'Main').
    /// </summary>
    /// <param name="keyword">the keyword (without whitespace)</param>
    /// <param name="passThroughHandler">receives the first line (including the keyword), the input reader and the output writer</param>
    public void RegisterPassThroughKeyword(string keyword, Action<string, TextReader, TextWriter> passThroughHandler) {

      if (string.IsNullOrWhiteSpace(keyword) || keyword.Any((character) => char.IsWhiteSpace(character))) {
        throw new ArgumentException("The pass-through keyword must not be empty or contain whitespace.", nameof(keyword));
      }

      if (passThroughHandler == null) {
        throw new ArgumentNullException(nameof(passThroughHandler));
      }

      _PassThroughKeyword = keyword;
      _PassThroughHandler = passThroughHandler;
    }

    /// <summary>
    /// Returns true, if the first word of the raw line exactly matches the registered pass-through keyword.
    /// </summary>
    private bool IsPassThroughKeywordLine(string line) {

      if (_PassThroughKeyword == null || _PassThroughHandler == null) {
        return false;
      }

      int endOfFirstWord = 0;

      while (endOfFirstWord < line.Length && !char.IsWhiteSpace(line[endOfFirstWord])) {
        endOfFirstWord++;
      }

      return string.Equals(line.Substring(0, endOfFirstWord), _PassThroughKeyword, StringComparison.Ordinal);
    }

    /// <summary>
    /// Returns true for the names of built-in commands.
    /// </summary>
    private static bool IsBuiltInCommand(string commandName) {
      return (string.Equals(commandName, "help", StringComparison.OrdinalIgnoreCase) || string.Equals(commandName, "exit", StringComparison.OrdinalIgnoreCase));
    }

    #endregion

    #region " Invocation "

    /// <summary>
    /// Invokes a command given as tokenized arguments (e.g. the commandline args of Main).
    /// Returns 0 on success, 1 for an unknown command / invalid arguments and 2 if the command failed
    /// (a command returning 'false' also counts as failed).
    /// </summary>
    public int InvokeCommand(string[] args) {

      if (args == null || args.Length == 0) {
        return 0;
      }

      string commandName = args[0];

      if (string.Equals(commandName, "help", StringComparison.OrdinalIgnoreCase) || commandName == "-?" || commandName == "/?" || commandName == "--help") {

        if (args.Length > 1) {
          this.PrintCommandHelp(args[1]);
        } else {
          this.PrintHelp();
        }

        return 0;
      }

      if (string.Equals(commandName, "exit", StringComparison.OrdinalIgnoreCase)) {
        _ExitRequested = true;
        return 0;
      }

      ConsoleCommand command;

      if (!_Commands.TryGetValue(commandName, out command)) {
        WriteColored("Unknown command '" + commandName + "' (type 'help' or press F1 for a list of commands).", ConsoleColor.Red);
        return 1;
      }

      object[] parameterValues;
      string errorMessage;

      if (!this.TryBindParameters(command, args.Skip(1).ToArray(), out parameterValues, out errorMessage)) {
        WriteColored(errorMessage, ConsoleColor.Red);
        this.PrintCommandHelp(command.Name);
        return 1;
      }

      object result;

      try {
        result = command.Method.Invoke(command.Target, parameterValues);
      } catch (TargetInvocationException ex) {

        Exception innerException = ex;

        if (ex.InnerException != null) {
          innerException = ex.InnerException;
        }

        WriteColored(innerException.GetType().Name + ": " + innerException.Message, ConsoleColor.Red);
        return 2;
      }

      this.WriteResult(command.Method.ReturnType, result);

      if (command.Method.ReturnType == typeof(bool) && !((bool)result)) {
        return 2;
      }

      return 0;
    }

    /// <summary>
    /// Invokes a command given as a single commandline string.
    /// </summary>
    public int InvokeCommand(string commandLine) {
      return this.InvokeCommand(Tokenize(commandLine));
    }

    /// <summary>
    /// Binds positional ('value') and named ('name=value') arguments to the method parameters.
    /// </summary>
    private bool TryBindParameters(ConsoleCommand command, string[] arguments, out object[] parameterValues, out string errorMessage) {

      ParameterInfo[] parameters = command.Method.GetParameters();
      parameterValues = new object[parameters.Length];
      bool[] assigned = new bool[parameters.Length];
      errorMessage = null;
      int positionalIndex = 0;

      foreach (string argument in arguments) {

        int parameterIndex = -1;
        string rawValue = argument;
        int equalsIndex = argument.IndexOf('=');

        if (equalsIndex > 0) {

          string parameterName = argument.Substring(0, equalsIndex).TrimStart('-', '/');

          for (int i = 0; i < parameters.Length; i++) {
            if (string.Equals(parameters[i].Name, parameterName, StringComparison.OrdinalIgnoreCase)) {
              parameterIndex = i;
              rawValue = argument.Substring(equalsIndex + 1);
              break;
            }
          }

        }

        if (parameterIndex < 0) {

          while (positionalIndex < parameters.Length && assigned[positionalIndex]) {
            positionalIndex++;
          }

          if (positionalIndex >= parameters.Length) {
            errorMessage = "Too many arguments for command '" + command.Name + "'.";
            return false;
          }

          parameterIndex = positionalIndex;
        }

        object convertedValue;

        if (!TryConvertValue(rawValue, parameters[parameterIndex].ParameterType, out convertedValue)) {
          errorMessage = "Invalid value '" + rawValue + "' for parameter '" + parameters[parameterIndex].Name + "' (" + GetTypeDisplayName(parameters[parameterIndex].ParameterType) + ").";
          return false;
        }

        parameterValues[parameterIndex] = convertedValue;
        assigned[parameterIndex] = true;
      }

      for (int i = 0; i < parameters.Length; i++) {

        if (assigned[i]) {
          continue;
        }

        if (parameters[i].HasDefaultValue) {
          parameterValues[i] = parameters[i].DefaultValue;
        } else {
          errorMessage = "Missing value for parameter '" + parameters[i].Name + "'.";
          return false;
        }

      }

      return true;
    }

    /// <summary>
    /// Converts a string into the given parameter type (simple types directly, everything else via JSON).
    /// </summary>
    private static bool TryConvertValue(string rawValue, Type targetType, out object value) {

      value = null;
      Type underlyingType = Nullable.GetUnderlyingType(targetType);

      if (underlyingType != null) {

        if (string.Equals(rawValue, "null", StringComparison.OrdinalIgnoreCase) || rawValue.Length == 0) {
          return true;
        }

        targetType = underlyingType;
      }

      try {

        if (targetType == typeof(string)) {
          value = rawValue;
        } else if (targetType == typeof(bool)) {

          if (rawValue == "1" || string.Equals(rawValue, "yes", StringComparison.OrdinalIgnoreCase)) {
            value = true;
          } else if (rawValue == "0" || string.Equals(rawValue, "no", StringComparison.OrdinalIgnoreCase)) {
            value = false;
          } else {
            value = bool.Parse(rawValue);
          }

        } else if (targetType.IsEnum) {
          value = Enum.Parse(targetType, rawValue, true);
        } else if (targetType == typeof(Guid)) {
          value = Guid.Parse(rawValue);
        } else if (targetType == typeof(DateTime)) {
          value = DateTime.Parse(rawValue, CultureInfo.InvariantCulture);
        } else if (targetType == typeof(TimeSpan)) {
          value = TimeSpan.Parse(rawValue, CultureInfo.InvariantCulture);
        } else if (targetType.IsPrimitive || targetType == typeof(decimal)) {
          value = Convert.ChangeType(rawValue, targetType, CultureInfo.InvariantCulture);
        } else {
          value = JsonConvert.DeserializeObject(rawValue, targetType);
        }

        return true;

      } catch (FormatException) {
        return false;
      } catch (OverflowException) {
        return false;
      } catch (ArgumentException) {
        return false;
      } catch (JsonException) {
        return false;
      }

    }

    /// <summary>
    /// Writes the result of a command (complex objects are written as JSON).
    /// </summary>
    private void WriteResult(Type returnType, object result) {

      if (returnType == typeof(void)) {
        return;
      }

      if (result == null) {
        WriteColored("(null)", ConsoleColor.DarkGray);
        return;
      }

      if (returnType == typeof(bool)) {

        if ((bool)result) {
          WriteColored("OK", ConsoleColor.Green);
        } else {
          WriteColored("FAILED", ConsoleColor.Red);
        }

        return;
      }

      if (result is string || result.GetType().IsPrimitive || result.GetType().IsEnum) {
        Console.WriteLine(result.ToString());
        return;
      }

      Console.WriteLine(JsonConvert.SerializeObject(result, Formatting.Indented));
    }

    #endregion

    #region " Interactive Loop "

    /// <summary>
    /// Runs the console loop until 'exit' is entered, ESC is pressed on an empty line or stdin ends.
    /// On an interactive console, a terminal-like line editor is used (LEFT/RIGHT, CTRL+LEFT/RIGHT, HOME/END,
    /// DEL, BACKSPACE, INSERT, UP/DOWN history, TAB completion, F1 help). With redirected streams, the loop runs
    /// in scripted mode (see the overload with 'input' and 'output').
    /// </summary>
    public void EnterConsoleLoop() {

      if (!IsConsoleInteractive()) {
        this.EnterConsoleLoop(Console.In, Console.Out);
        return;
      }

      _ExitRequested = false;

      if (!string.IsNullOrWhiteSpace(this.Title)) {
        WriteColored(this.Title, ConsoleColor.Cyan);
      }

      WriteColored("Type 'help' or press F1 for a list of commands, 'exit' or ESC to quit.", ConsoleColor.DarkGray);

      while (!_ExitRequested) {

        string line = this.ReadLineWithAssistance();

        if (line == null) {
          return;
        }

        if (string.IsNullOrWhiteSpace(line)) {
          continue;
        }

        if (_History.Count == 0 || _History[_History.Count - 1] != line) {
          _History.Add(line);
        }

        this.InvokeCommand(line);
      }

    }

    /// <summary>
    /// Runs the console loop in scripted mode (no title, no hints, no prompt, no history) reading the lines
    /// from 'input' until 'exit' is entered or the input ends. If the very first line starts with the registered
    /// pass-through keyword, the line, 'input' and 'output' are handed over to the pass-through handler and the
    /// loop ends when the handler returns - in this case the adapter itself neither reads nor writes anything.
    /// Command results are written to 'Console.Out' (usually the same as 'output').
    /// </summary>
    /// <param name="input">the reader for the command lines (usually 'Console.In')</param>
    /// <param name="output">the writer which is handed over to the pass-through handler (usually 'Console.Out')</param>
    public void EnterConsoleLoop(TextReader input, TextWriter output) {

      if (input == null) {
        throw new ArgumentNullException(nameof(input));
      }

      if (output == null) {
        throw new ArgumentNullException(nameof(output));
      }

      _ExitRequested = false;
      bool isFirstLine = true;

      while (!_ExitRequested) {

        string line = input.ReadLine();

        if (line == null) {
          return;
        }

        if (isFirstLine && this.IsPassThroughKeywordLine(line)) {
          _PassThroughHandler.Invoke(line, input, output);
          return;
        }

        isFirstLine = false;

        if (string.IsNullOrWhiteSpace(line)) {
          continue;
        }

        this.InvokeCommand(line);
      }

    }

    /// <summary>
    /// Creates a reader which first returns the given (already consumed) line and then continues with 'remainingInput'.
    /// Intended for pass-through handlers whose target can only consume a reader (e.g. by 'Console.SetIn(...)').
    /// </summary>
    public static TextReader CreateLineReplayingReader(string alreadyReadLine, TextReader remainingInput) {

      if (remainingInput == null) {
        throw new ArgumentNullException(nameof(remainingInput));
      }

      return new LineReplayingReader(alreadyReadLine, remainingInput);
    }

    /// <summary>
    /// Reads a line with a terminal-like line editor, F1 help, TAB completion and history.
    /// Returns null when ESC is pressed on an empty line.
    /// </summary>
    private string ReadLineWithAssistance() {

      ConsoleLineEditor editor = new ConsoleLineEditor();
      int historyIndex = _History.Count;
      string historyDraft = string.Empty;
      string completionPrefix = null;
      int completionIndex = -1;

      this.BeginLineRendering();

      while (true) {

        ConsoleKeyInfo key = Console.ReadKey(true);

        if (key.Key != ConsoleKey.Tab) {
          completionPrefix = null;
          completionIndex = -1;
        }

        if (key.Key == ConsoleKey.Enter) {
          editor.MoveEnd();
          this.RenderLine(editor);
          Console.WriteLine();
          return editor.Text;
        }

        if (key.Key == ConsoleKey.Escape) {

          if (editor.Text.Length == 0) {
            Console.WriteLine();
            return null;
          }

          editor.SetText(string.Empty);
          historyIndex = _History.Count;

        } else if (key.Key == ConsoleKey.F1) {

          editor.MoveEnd();
          this.RenderLine(editor);
          Console.WriteLine();
          string[] tokens = Tokenize(editor.Text);

          if (tokens.Length > 0 && _Commands.ContainsKey(tokens[0])) {
            this.PrintCommandHelp(tokens[0]);
          } else {
            this.PrintHelp();
          }

          this.BeginLineRendering();

        } else if (key.Key == ConsoleKey.Tab) {

          string current = editor.Text;

          if (current.Contains(' ')) {
            continue;
          }

          if (completionPrefix == null) {
            completionPrefix = current;
          }

          string[] candidates = this.GetCommandNames().Where((name) => name.StartsWith(completionPrefix, StringComparison.OrdinalIgnoreCase)).ToArray();

          if (candidates.Length > 0) {
            completionIndex = (completionIndex + 1) % candidates.Length;
            editor.SetText(candidates[completionIndex]);
          }

        } else if (key.Key == ConsoleKey.UpArrow) {

          if (historyIndex > 0) {

            if (historyIndex == _History.Count) {
              historyDraft = editor.Text;
            }

            historyIndex--;
            editor.SetText(_History[historyIndex]);
          }

        } else if (key.Key == ConsoleKey.DownArrow) {

          if (historyIndex < _History.Count - 1) {
            historyIndex++;
            editor.SetText(_History[historyIndex]);
          } else if (historyIndex == _History.Count - 1) {
            historyIndex = _History.Count;
            editor.SetText(historyDraft);
          }

        } else if (!editor.ProcessKey(key)) {
          continue;
        }

        this.RenderLine(editor);
      }

    }

    /// <summary>
    /// Writes the prompt and remembers the screen position where the edited text starts.
    /// </summary>
    private void BeginLineRendering() {

      Console.Write(this.Prompt);
      _LineStartLeft = Console.CursorLeft;
      _LineStartTop = Console.CursorTop;
      _RenderedLength = 0;
    }

    /// <summary>
    /// Redraws the edited text (also when it wraps over multiple screen rows), clears the remainders of a longer
    /// previous text and places the cursor at the editor position. Scrolling of the screen buffer is compensated by
    /// re-evaluating the start row from the cursor position after writing.
    /// </summary>
    private void RenderLine(ConsoleLineEditor editor) {

      int width = Console.BufferWidth;
      string text = editor.Text;
      int padding = Math.Max(0, _RenderedLength - text.Length);

      Console.SetCursorPosition(_LineStartLeft, _LineStartTop);
      Console.Write(text + new string(' ', padding));

      int endIndex = _LineStartLeft + text.Length + padding;

      if (endIndex > 0) {

        int rowsBelowStart = endIndex / width;

        // some terminals delay the wrap when the last column is written (cursor stays in the last column)
        if (endIndex % width == 0 && Console.CursorLeft != 0) {
          rowsBelowStart = rowsBelowStart - 1;
        }

        _LineStartTop = Math.Max(0, Console.CursorTop - rowsBelowStart);
      }

      _RenderedLength = text.Length;

      int cursorIndex = _LineStartLeft + editor.CursorPosition;
      int cursorTop = Math.Min(_LineStartTop + (cursorIndex / width), Console.BufferHeight - 1);

      Console.SetCursorPosition(cursorIndex % width, cursorTop);
    }

    #endregion

    #region " Help "

    /// <summary>
    /// Prints a list of all commands with their summaries.
    /// </summary>
    public void PrintHelp() {

      WriteColored("Available commands:", ConsoleColor.Cyan);
      int nameWidth = Math.Max(6, this.GetCommandNames().Max((name) => name.Length)) + 2;

      foreach (ConsoleCommand command in _Commands.Values.OrderBy((c) => c.Name, StringComparer.OrdinalIgnoreCase)) {
        Console.WriteLine("  " + command.Name.PadRight(nameWidth) + command.Summary);
      }

      Console.WriteLine("  " + "help".PadRight(nameWidth) + "Shows this list or the details of a command ('help <command>').");
      Console.WriteLine("  " + "exit".PadRight(nameWidth) + "Leaves the interactive mode.");
    }

    /// <summary>
    /// Prints the syntax and parameter documentation of a single command.
    /// </summary>
    public void PrintCommandHelp(string commandName) {

      ConsoleCommand command;

      if (!_Commands.TryGetValue(commandName, out command)) {
        this.PrintHelp();
        return;
      }

      StringBuilder syntax = new StringBuilder(command.Name);
      ParameterInfo[] parameters = command.Method.GetParameters();

      foreach (ParameterInfo parameter in parameters) {

        if (parameter.HasDefaultValue) {
          syntax.Append(" [" + parameter.Name + "=" + FormatDefaultValue(parameter.DefaultValue) + "]");
        } else {
          syntax.Append(" <" + parameter.Name + ">");
        }

      }

      WriteColored(syntax.ToString(), ConsoleColor.Cyan);

      if (!string.IsNullOrWhiteSpace(command.Summary)) {
        Console.WriteLine("  " + command.Summary);
      }

      foreach (ParameterInfo parameter in parameters) {
        string parameterDocumentation = this.GetXmlDocumentation(command.Method, "param", parameter.Name);
        Console.WriteLine("    " + parameter.Name + " (" + GetTypeDisplayName(parameter.ParameterType) + "): " + parameterDocumentation);
      }

    }

    /// <summary>
    /// Returns all command names including the built-in ones.
    /// </summary>
    private string[] GetCommandNames() {

      List<string> names = new List<string>(_Commands.Keys);
      names.Add("help");
      names.Add("exit");
      names.Sort(StringComparer.OrdinalIgnoreCase);

      return names.ToArray();
    }

    /// <summary>
    /// Formats a default value for the syntax help.
    /// </summary>
    private static string FormatDefaultValue(object defaultValue) {

      if (defaultValue == null) {
        return "null";
      }

      if (defaultValue is bool) {
        return defaultValue.ToString().ToLowerInvariant();
      }

      return defaultValue.ToString();
    }

    /// <summary>
    /// Returns a short display name for a type.
    /// </summary>
    private static string GetTypeDisplayName(Type type) {

      Type underlyingType = Nullable.GetUnderlyingType(type);

      if (underlyingType != null) {
        return underlyingType.Name + "?";
      }

      if (type.IsEnum) {
        return string.Join("|", Enum.GetNames(type));
      }

      return type.Name;
    }

    /// <summary>
    /// Reads the XML documentation (summary or param) of a method if the documentation file is deployed.
    /// </summary>
    private string GetXmlDocumentation(MethodInfo method, string elementName, string parameterName) {

      XDocument documentation = this.LoadXmlDocumentation(method.DeclaringType.Assembly);

      if (documentation == null) {
        return string.Empty;
      }

      string memberName = "M:" + method.DeclaringType.FullName.Replace('+', '.') + "." + method.Name;
      ParameterInfo[] parameters = method.GetParameters();

      if (parameters.Length > 0) {
        memberName = memberName + "(" + string.Join(",", parameters.Select((p) => GetXmlDocTypeName(p.ParameterType))) + ")";
      }

      XElement member = documentation.Descendants("member").FirstOrDefault((m) => (string)m.Attribute("name") == memberName);

      if (member == null) {
        return string.Empty;
      }

      XElement element;

      if (parameterName == null) {
        element = member.Element(elementName);
      } else {
        element = member.Elements(elementName).FirstOrDefault((e) => (string)e.Attribute("name") == parameterName);
      }

      if (element == null) {
        return string.Empty;
      }

      return string.Join(" ", element.Value.Split(new char[] { '\r', '\n', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// Returns the type name as used in XML documentation member ids.
    /// </summary>
    private static string GetXmlDocTypeName(Type type) {

      if (type.IsGenericType) {
        string genericName = type.GetGenericTypeDefinition().FullName;
        genericName = genericName.Substring(0, genericName.IndexOf('`'));
        return genericName + "{" + string.Join(",", type.GetGenericArguments().Select((t) => GetXmlDocTypeName(t))) + "}";
      }

      return type.FullName.Replace('+', '.');
    }

    /// <summary>
    /// Loads (and caches) the XML documentation file of an assembly.
    /// </summary>
    private XDocument LoadXmlDocumentation(Assembly assembly) {

      XDocument documentation;

      if (_XmlDocumentations.TryGetValue(assembly, out documentation)) {
        return documentation;
      }

      documentation = null;

      if (!string.IsNullOrEmpty(assembly.Location)) {

        string xmlFileName = System.IO.Path.ChangeExtension(assembly.Location, ".xml");

        if (System.IO.File.Exists(xmlFileName)) {
          documentation = XDocument.Load(xmlFileName);
        }

      }

      _XmlDocumentations[assembly] = documentation;
      return documentation;
    }

    #endregion

    #region " Helpers "

    /// <summary>
    /// Splits a commandline into tokens (double quotes group blanks, '\"' is an escaped quote).
    /// </summary>
    public static string[] Tokenize(string commandLine) {

      List<string> tokens = new List<string>();

      if (commandLine == null) {
        return tokens.ToArray();
      }

      StringBuilder currentToken = new StringBuilder();
      bool withinQuotes = false;
      bool hasToken = false;

      for (int i = 0; i < commandLine.Length; i++) {

        char character = commandLine[i];

        if (character == '\\' && i + 1 < commandLine.Length && commandLine[i + 1] == '"') {
          currentToken.Append('"');
          hasToken = true;
          i++;
        } else if (character == '"') {
          withinQuotes = !withinQuotes;
          hasToken = true;
        } else if (char.IsWhiteSpace(character) && !withinQuotes) {

          if (hasToken) {
            tokens.Add(currentToken.ToString());
            currentToken.Clear();
            hasToken = false;
          }

        } else {
          currentToken.Append(character);
          hasToken = true;
        }

      }

      if (hasToken) {
        tokens.Add(currentToken.ToString());
      }

      return tokens.ToArray();
    }

    /// <summary>
    /// Writes a colored line to the console.
    /// </summary>
    private static void WriteColored(string message, ConsoleColor color) {

      ConsoleColor previousColor = Console.ForegroundColor;

      try {
        Console.ForegroundColor = color;
        Console.WriteLine(message);
      } finally {
        Console.ForegroundColor = previousColor;
      }

    }

    #endregion

    /// <summary>
    /// A registered command.
    /// </summary>
    private class ConsoleCommand {

      private string _Name;
      private object _Target;
      private MethodInfo _Method;
      private string _Summary;

      /// <summary>
      /// The command name.
      /// </summary>
      public string Name {
        get {
          return _Name;
        }
        set {
          _Name = value;
        }
      }

      /// <summary>
      /// The object on which the method is invoked.
      /// </summary>
      public object Target {
        get {
          return _Target;
        }
        set {
          _Target = value;
        }
      }

      /// <summary>
      /// The method to invoke.
      /// </summary>
      public MethodInfo Method {
        get {
          return _Method;
        }
        set {
          _Method = value;
        }
      }

      /// <summary>
      /// The summary from the XML documentation.
      /// </summary>
      public string Summary {
        get {
          return _Summary;
        }
        set {
          _Summary = value;
        }
      }

    }

    /// <summary>
    /// A reader which first returns an already consumed line and then delegates to the remaining input.
    /// </summary>
    private class LineReplayingReader : TextReader {

      private string _PendingLine;
      private int _PendingPosition = 0;
      private readonly TextReader _RemainingInput;

      /// <summary>
      /// Creates the reader ('alreadyReadLine' = null replays nothing).
      /// </summary>
      public LineReplayingReader(string alreadyReadLine, TextReader remainingInput) {

        if (alreadyReadLine != null) {
          _PendingLine = alreadyReadLine + "\n";
        }

        _RemainingInput = remainingInput;
      }

      /// <summary>
      /// Returns the next character without consuming it.
      /// </summary>
      public override int Peek() {

        if (_PendingLine != null) {
          return _PendingLine[_PendingPosition];
        }

        return _RemainingInput.Peek();
      }

      /// <summary>
      /// Reads the next character.
      /// </summary>
      public override int Read() {

        if (_PendingLine != null) {

          char character = _PendingLine[_PendingPosition];
          _PendingPosition++;

          if (_PendingPosition >= _PendingLine.Length) {
            _PendingLine = null;
          }

          return character;
        }

        return _RemainingInput.Read();
      }

      /// <summary>
      /// Reads the next line (the replayed line is returned without its line break).
      /// </summary>
      public override string ReadLine() {

        if (_PendingLine != null) {

          string line = _PendingLine.Substring(_PendingPosition, _PendingLine.Length - _PendingPosition - 1);
          _PendingLine = null;

          return line;
        }

        return _RemainingInput.ReadLine();
      }

    }

  }

  /// <summary>
  /// The pure (screen independent) editing logic of the interactive line editor: a text with a cursor position
  /// and the editing operations of a common terminal (insert/overwrite, cursor and word movement, HOME/END,
  /// DEL, BACKSPACE, CTRL+BACKSPACE, CTRL+DEL, CTRL+HOME, CTRL+END).
  /// </summary>
  public class ConsoleLineEditor {

    private readonly StringBuilder _Buffer = new StringBuilder();
    private int _CursorPosition = 0;
    private bool _OverwriteMode = false;

    /// <summary>
    /// The current text.
    /// </summary>
    public string Text {
      get {
        return _Buffer.ToString();
      }
    }

    /// <summary>
    /// The cursor position (0 = before the first character, Text.Length = behind the last character).
    /// </summary>
    public int CursorPosition {
      get {
        return _CursorPosition;
      }
    }

    /// <summary>
    /// True, if typed characters replace the character under the cursor (toggled by INSERT).
    /// </summary>
    public bool OverwriteMode {
      get {
        return _OverwriteMode;
      }
      set {
        _OverwriteMode = value;
      }
    }

    /// <summary>
    /// Replaces the text and places the cursor at its end.
    /// </summary>
    public void SetText(string text) {

      _Buffer.Clear();

      if (text != null) {
        _Buffer.Append(text);
      }

      _CursorPosition = _Buffer.Length;
    }

    /// <summary>
    /// Applies an editing key. Returns false, if the key is not an editing key (nothing changed).
    /// </summary>
    public bool ProcessKey(ConsoleKeyInfo key) {

      bool control = ((key.Modifiers & ConsoleModifiers.Control) != 0);

      switch (key.Key) {

        case ConsoleKey.LeftArrow:

          if (control) {
            this.MoveWordLeft();
          } else {
            this.MoveLeft();
          }

          return true;

        case ConsoleKey.RightArrow:

          if (control) {
            this.MoveWordRight();
          } else {
            this.MoveRight();
          }

          return true;

        case ConsoleKey.Home:

          if (control) {
            this.DeleteToStart();
          } else {
            this.MoveHome();
          }

          return true;

        case ConsoleKey.End:

          if (control) {
            this.DeleteToEnd();
          } else {
            this.MoveEnd();
          }

          return true;

        case ConsoleKey.Backspace:

          if (control) {
            this.DeleteWordLeft();
          } else {
            this.Backspace();
          }

          return true;

        case ConsoleKey.Delete:

          if (control) {
            this.DeleteWordRight();
          } else {
            this.Delete();
          }

          return true;

        case ConsoleKey.Insert:
          _OverwriteMode = !_OverwriteMode;
          return true;
      }

      if (key.KeyChar == '\0' || char.IsControl(key.KeyChar)) {
        return false;
      }

      this.Type(key.KeyChar);

      return true;
    }

    /// <summary>
    /// Inserts (or overwrites in overwrite mode) a character at the cursor position.
    /// </summary>
    public void Type(char character) {

      if (_OverwriteMode && _CursorPosition < _Buffer.Length) {
        _Buffer[_CursorPosition] = character;
      } else {
        _Buffer.Insert(_CursorPosition, character);
      }

      _CursorPosition++;
    }

    /// <summary>
    /// Deletes the character left of the cursor.
    /// </summary>
    public void Backspace() {

      if (_CursorPosition > 0) {
        _Buffer.Remove(_CursorPosition - 1, 1);
        _CursorPosition--;
      }

    }

    /// <summary>
    /// Deletes the character under (right of) the cursor.
    /// </summary>
    public void Delete() {

      if (_CursorPosition < _Buffer.Length) {
        _Buffer.Remove(_CursorPosition, 1);
      }

    }

    /// <summary>
    /// Moves the cursor one character to the left.
    /// </summary>
    public void MoveLeft() {

      if (_CursorPosition > 0) {
        _CursorPosition--;
      }

    }

    /// <summary>
    /// Moves the cursor one character to the right.
    /// </summary>
    public void MoveRight() {

      if (_CursorPosition < _Buffer.Length) {
        _CursorPosition++;
      }

    }

    /// <summary>
    /// Moves the cursor to the start of the line.
    /// </summary>
    public void MoveHome() {
      _CursorPosition = 0;
    }

    /// <summary>
    /// Moves the cursor to the end of the line.
    /// </summary>
    public void MoveEnd() {
      _CursorPosition = _Buffer.Length;
    }

    /// <summary>
    /// Moves the cursor to the start of the current or previous word.
    /// </summary>
    public void MoveWordLeft() {
      _CursorPosition = this.FindWordStartLeft();
    }

    /// <summary>
    /// Moves the cursor to the start of the next word (or to the end of the line).
    /// </summary>
    public void MoveWordRight() {
      _CursorPosition = this.FindWordStartRight();
    }

    /// <summary>
    /// Deletes from the start of the current or previous word up to the cursor.
    /// </summary>
    public void DeleteWordLeft() {

      int wordStart = this.FindWordStartLeft();
      _Buffer.Remove(wordStart, _CursorPosition - wordStart);
      _CursorPosition = wordStart;
    }

    /// <summary>
    /// Deletes from the cursor up to the start of the next word.
    /// </summary>
    public void DeleteWordRight() {

      int nextWordStart = this.FindWordStartRight();
      _Buffer.Remove(_CursorPosition, nextWordStart - _CursorPosition);
    }

    /// <summary>
    /// Deletes everything left of the cursor.
    /// </summary>
    public void DeleteToStart() {

      _Buffer.Remove(0, _CursorPosition);
      _CursorPosition = 0;
    }

    /// <summary>
    /// Deletes everything right of the cursor.
    /// </summary>
    public void DeleteToEnd() {
      _Buffer.Length = _CursorPosition;
    }

    /// <summary>
    /// Returns the start index of the word left of the cursor (skipping whitespace first).
    /// </summary>
    private int FindWordStartLeft() {

      int position = _CursorPosition;

      while (position > 0 && char.IsWhiteSpace(_Buffer[position - 1])) {
        position--;
      }

      while (position > 0 && !char.IsWhiteSpace(_Buffer[position - 1])) {
        position--;
      }

      return position;
    }

    /// <summary>
    /// Returns the start index of the next word right of the cursor (or the text length).
    /// </summary>
    private int FindWordStartRight() {

      int position = _CursorPosition;

      while (position < _Buffer.Length && !char.IsWhiteSpace(_Buffer[position])) {
        position++;
      }

      while (position < _Buffer.Length && char.IsWhiteSpace(_Buffer[position])) {
        position++;
      }

      return position;
    }

  }

}
