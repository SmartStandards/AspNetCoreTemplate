using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml.Linq;

// Interactive console helper: public methods of registered objects become console commands.
// Supports one-shot invocation (commandline args) and an interactive loop with
// F1 help, TAB completion and command history. Only depends on 'Newtonsoft.Json'.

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
    /// Runs the interactive loop until 'exit' is entered or ESC is pressed on an empty line.
    /// Supports F1 (help for the current command), TAB (completion) and UP/DOWN (history).
    /// </summary>
    public void EnterConsoleLoop() {

      _ExitRequested = false;

      if (!string.IsNullOrWhiteSpace(this.Title)) {
        WriteColored(this.Title, ConsoleColor.Cyan);
      }

      WriteColored("Type 'help' or press F1 for a list of commands, 'exit' or ESC to quit.", ConsoleColor.DarkGray);

      while (!_ExitRequested) {

        string line;

        if (IsConsoleInteractive()) {
          line = this.ReadLineWithAssistance();
        } else {
          Console.Write(this.Prompt);
          line = Console.ReadLine();
        }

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
    /// Reads a line with F1 help, TAB completion and history. Returns null when ESC is pressed on an empty line.
    /// </summary>
    private string ReadLineWithAssistance() {

      StringBuilder buffer = new StringBuilder();
      int historyIndex = _History.Count;
      string completionPrefix = null;
      int completionIndex = -1;

      Console.Write(this.Prompt);

      while (true) {

        ConsoleKeyInfo key = Console.ReadKey(true);

        if (key.Key != ConsoleKey.Tab) {
          completionPrefix = null;
          completionIndex = -1;
        }

        if (key.Key == ConsoleKey.Enter) {
          Console.WriteLine();
          return buffer.ToString();
        }

        if (key.Key == ConsoleKey.Escape) {

          if (buffer.Length == 0) {
            Console.WriteLine();
            return null;
          }

          this.ReplaceLine(buffer, string.Empty);

        } else if (key.Key == ConsoleKey.Backspace) {

          if (buffer.Length > 0) {
            buffer.Length = buffer.Length - 1;
            Console.Write("\b \b");
          }

        } else if (key.Key == ConsoleKey.F1) {

          Console.WriteLine();
          string[] tokens = Tokenize(buffer.ToString());

          if (tokens.Length > 0 && _Commands.ContainsKey(tokens[0])) {
            this.PrintCommandHelp(tokens[0]);
          } else {
            this.PrintHelp();
          }

          Console.Write(this.Prompt + buffer.ToString());

        } else if (key.Key == ConsoleKey.Tab) {

          string current = buffer.ToString();

          if (current.Contains(' ')) {
            continue;
          }

          if (completionPrefix == null) {
            completionPrefix = current;
          }

          string[] candidates = this.GetCommandNames().Where((name) => name.StartsWith(completionPrefix, StringComparison.OrdinalIgnoreCase)).ToArray();

          if (candidates.Length > 0) {
            completionIndex = (completionIndex + 1) % candidates.Length;
            this.ReplaceLine(buffer, candidates[completionIndex]);
          }

        } else if (key.Key == ConsoleKey.UpArrow) {

          if (historyIndex > 0) {
            historyIndex--;
            this.ReplaceLine(buffer, _History[historyIndex]);
          }

        } else if (key.Key == ConsoleKey.DownArrow) {

          if (historyIndex < _History.Count - 1) {
            historyIndex++;
            this.ReplaceLine(buffer, _History[historyIndex]);
          } else {
            historyIndex = _History.Count;
            this.ReplaceLine(buffer, string.Empty);
          }

        } else if (!char.IsControl(key.KeyChar)) {
          buffer.Append(key.KeyChar);
          Console.Write(key.KeyChar);
        }

      }

    }

    /// <summary>
    /// Replaces the currently edited line on screen and in the buffer.
    /// </summary>
    private void ReplaceLine(StringBuilder buffer, string newContent) {

      Console.Write(new string('\b', buffer.Length) + new string(' ', buffer.Length) + new string('\b', buffer.Length));
      buffer.Clear();
      buffer.Append(newContent);
      Console.Write(newContent);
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

  }

}
