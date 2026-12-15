using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;

namespace TemplateNamespace.Tests {

  /// <summary>
  /// Tests for the ConsoleAdapter (commands, binding, tokenizing, scripted loop and pass-through mode).
  /// Not parallelized, because 'Console.Out' is redirected (process-wide state).
  /// </summary>
  [TestClass]
  [DoNotParallelize]
  public class ConsoleAdapterTests {

    private TextWriter _OriginalOut;
    private StringWriter _CapturedOut;

    /// <summary>
    /// Captures 'Console.Out'.
    /// </summary>
    [TestInitialize]
    public void Initialize() {

      _OriginalOut = Console.Out;
      _CapturedOut = new StringWriter();
      Console.SetOut(_CapturedOut);
    }

    /// <summary>
    /// Restores 'Console.Out'.
    /// </summary>
    [TestCleanup]
    public void Cleanup() {

      Console.SetOut(_OriginalOut);
    }

    #region " Demo target "

    /// <summary>
    /// Commands used by the tests.
    /// </summary>
    public class TestCommands {

      private int _CallCount = 0;

      /// <summary>
      /// Number of invocations.
      /// </summary>
      public int GetCallCount() {
        return _CallCount;
      }

      /// <summary>
      /// Adds two numbers.
      /// </summary>
      public int Add(int a, int b) {

        _CallCount++;

        return a + b;
      }

      /// <summary>
      /// Greets someone.
      /// </summary>
      public string Greet(string name, bool loud = false) {

        _CallCount++;

        if (loud) {
          return ("Hello " + name).ToUpperInvariant();
        }

        return "Hello " + name;
      }

      /// <summary>
      /// Returns the given flag.
      /// </summary>
      public bool Check(bool ok) {
        return ok;
      }

      /// <summary>
      /// Always throws.
      /// </summary>
      public void Fail() {
        throw new InvalidOperationException("boom");
      }

    }

    #endregion

    #region " Tokenize / InvokeCommand "

    [TestMethod]
    public void Tokenize_QuotesAndEscapes_AreHandled() {

      string[] tokens = ConsoleAdapter.Tokenize("Cmd  \"a b\" c=\"d e\" \\\"x\\\" \"\"");

      CollectionAssert.AreEqual(new string[] { "Cmd", "a b", "c=d e", "\"x\"", "" }, tokens);
      Assert.AreEqual(0, ConsoleAdapter.Tokenize(null).Length);
      Assert.AreEqual(0, ConsoleAdapter.Tokenize("   ").Length);
    }

    [TestMethod]
    public void InvokeCommand_PositionalAndNamedArgs_AreBound() {

      ConsoleAdapter adapter = CreateAdapter(out TestCommands commands);

      Assert.AreEqual(0, adapter.InvokeCommand("Add 2 3"));
      Assert.AreEqual(0, adapter.InvokeCommand("add b=10 a=1"));
      Assert.AreEqual(0, adapter.InvokeCommand("Greet World loud=yes"));

      string output = _CapturedOut.ToString();
      StringAssert.Contains(output, "5");
      StringAssert.Contains(output, "11");
      StringAssert.Contains(output, "HELLO WORLD");
      Assert.AreEqual(3, commands.GetCallCount());
    }

    [TestMethod]
    public void InvokeCommand_ErrorCases_ReturnExitCodes() {

      ConsoleAdapter adapter = CreateAdapter(out TestCommands commands);

      Assert.AreEqual(1, adapter.InvokeCommand("DoesNotExist"));
      Assert.AreEqual(1, adapter.InvokeCommand("Add 1"));
      Assert.AreEqual(1, adapter.InvokeCommand("Add x 1"));
      Assert.AreEqual(1, adapter.InvokeCommand("Add 1 2 3"));
      Assert.AreEqual(2, adapter.InvokeCommand("Fail"));
      Assert.AreEqual(2, adapter.InvokeCommand("Check false"));
      Assert.AreEqual(0, adapter.InvokeCommand("Check true"));
      Assert.AreEqual(0, adapter.InvokeCommand(new string[0]));

      StringAssert.Contains(_CapturedOut.ToString(), "boom");
    }

    [TestMethod]
    public void RegisterInvokationTarget_DuplicateOrBuiltInNames_Throw() {

      ConsoleAdapter adapter = CreateAdapter(out TestCommands commands);

      Assert.ThrowsExactly<InvalidOperationException>(
        () => {
          adapter.RegisterInvokationTarget(new TestCommands());
        }
      );

      // a prefix avoids the collision
      adapter.RegisterInvokationTarget(new TestCommands(), "Other");
      Assert.AreEqual(0, adapter.InvokeCommand("OtherAdd 1 1"));
    }

    #endregion

    #region " Scripted loop / pass-through "

    [TestMethod]
    public void ScriptedLoop_WritesNoPromptTitleOrHints() {

      ConsoleAdapter adapter = CreateAdapter(out TestCommands commands);
      adapter.Title = "MY TITLE";
      adapter.Prompt = "PROMPT> ";

      adapter.EnterConsoleLoop(new StringReader("Add 1 2\n\nGreet Bob\n"), _CapturedOut);

      string output = _CapturedOut.ToString();
      Assert.AreEqual("3" + Environment.NewLine + "Hello Bob" + Environment.NewLine, output);
    }

    [TestMethod]
    public void ScriptedLoop_ExitStopsReading() {

      ConsoleAdapter adapter = CreateAdapter(out TestCommands commands);
      StringReader input = new StringReader("Add 1 2\nexit\nAdd 3 4\n");

      adapter.EnterConsoleLoop(input, _CapturedOut);

      Assert.AreEqual(1, commands.GetCallCount());
      Assert.AreEqual("Add 3 4", input.ReadLine());
    }

    [TestMethod]
    public void PassThrough_KeywordInFirstLine_HandsOverRawStreams() {

      ConsoleAdapter adapter = CreateAdapter(out TestCommands commands);
      StringReader input = new StringReader("UJMW? #INFO\nAdd {\"a\":1} #T1\nSTOP\n");

      string receivedLine = null;
      TextReader receivedInput = null;
      TextWriter receivedOutput = null;
      string remainingInput = null;

      adapter.RegisterPassThroughKeyword("UJMW?", (line, reader, writer) => {
        receivedLine = line;
        receivedInput = reader;
        receivedOutput = writer;
        remainingInput = reader.ReadToEnd();
      });

      adapter.EnterConsoleLoop(input, _CapturedOut);

      Assert.AreEqual("UJMW? #INFO", receivedLine);
      Assert.AreSame(input, receivedInput);
      Assert.AreSame(_CapturedOut, receivedOutput);
      Assert.AreEqual("Add {\"a\":1} #T1\nSTOP\n", remainingInput);
      Assert.AreEqual(string.Empty, _CapturedOut.ToString(), "the adapter must not write anything");
      Assert.AreEqual(0, commands.GetCallCount());
    }

    [TestMethod]
    public void PassThrough_KeywordWithoutArguments_IsDetected() {

      ConsoleAdapter adapter = CreateAdapter(out TestCommands commands);
      bool invoked = false;

      adapter.RegisterPassThroughKeyword("UJMW?", (line, reader, writer) => {
        invoked = true;
      });

      adapter.EnterConsoleLoop(new StringReader("UJMW?\nAdd 1 2\n"), _CapturedOut);

      Assert.IsTrue(invoked);
      Assert.AreEqual(0, commands.GetCallCount(), "the loop ends after the handler returned");
    }

    [TestMethod]
    public void PassThrough_IsCaseSensitiveAndExactOnFirstWord() {

      string[] nonMatchingFirstLines = new string[] { "ujmw? #INFO", "UJMW?? #INFO", " UJMW? #INFO", "UJMW", "XUJMW?" };

      foreach (string firstLine in nonMatchingFirstLines) {

        ConsoleAdapter adapter = CreateAdapter(out TestCommands commands);
        bool invoked = false;

        adapter.RegisterPassThroughKeyword("UJMW?", (line, reader, writer) => {
          invoked = true;
        });

        adapter.EnterConsoleLoop(new StringReader(firstLine + "\n"), _CapturedOut);

        Assert.IsFalse(invoked, "first line: '" + firstLine + "'");
      }

    }

    [TestMethod]
    public void PassThrough_OnlyHonoredAsFirstLine() {

      ConsoleAdapter adapter = CreateAdapter(out TestCommands commands);
      bool invoked = false;

      adapter.RegisterPassThroughKeyword("UJMW?", (line, reader, writer) => {
        invoked = true;
      });

      adapter.EnterConsoleLoop(new StringReader("Add 1 2\nUJMW? #INFO\n"), _CapturedOut);

      Assert.IsFalse(invoked);
      Assert.AreEqual(1, commands.GetCallCount());
    }

    [TestMethod]
    public void RegisterPassThroughKeyword_InvalidArguments_Throw() {

      ConsoleAdapter adapter = new ConsoleAdapter();

      Assert.ThrowsExactly<ArgumentException>(
        () => {
          adapter.RegisterPassThroughKeyword(" ", (line, reader, writer) => { });
        }
      );

      Assert.ThrowsExactly<ArgumentException>(
        () => {
          adapter.RegisterPassThroughKeyword("A B", (line, reader, writer) => { });
        }
      );

      Assert.ThrowsExactly<ArgumentNullException>(
        () => {
          adapter.RegisterPassThroughKeyword("UJMW?", null);
        }
      );

    }

    [TestMethod]
    public void LineReplayingReader_ReplaysFirstLineThenContinues() {

      TextReader reader = ConsoleAdapter.CreateLineReplayingReader("UJMW? #INFO", new StringReader("second\nthird"));

      Assert.AreEqual("UJMW? #INFO", reader.ReadLine());
      Assert.AreEqual("second", reader.ReadLine());
      Assert.AreEqual("third", reader.ReadLine());
      Assert.IsNull(reader.ReadLine());

      TextReader charReader = ConsoleAdapter.CreateLineReplayingReader("ab", new StringReader("c"));

      Assert.AreEqual('a', (char)charReader.Peek());
      Assert.AreEqual("ab\nc", charReader.ReadToEnd());
    }

    #endregion

    #region " Helpers "

    /// <summary>
    /// Creates an adapter with registered test commands.
    /// </summary>
    private static ConsoleAdapter CreateAdapter(out TestCommands commands) {

      commands = new TestCommands();
      ConsoleAdapter adapter = new ConsoleAdapter();
      adapter.RegisterInvokationTarget(commands);

      return adapter;
    }

    #endregion

  }

}
