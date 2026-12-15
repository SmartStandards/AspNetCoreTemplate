using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;

namespace TemplateNamespace.Tests {

  /// <summary>
  /// Tests for the screen independent editing logic of the interactive line editor.
  /// </summary>
  [TestClass]
  public class ConsoleLineEditorTests {

    [TestMethod]
    public void Typing_AppendsAtEnd() {

      ConsoleLineEditor editor = new ConsoleLineEditor();

      TypeText(editor, "Add 1");

      Assert.AreEqual("Add 1", editor.Text);
      Assert.AreEqual(5, editor.CursorPosition);
    }

    [TestMethod]
    public void ArrowKeys_MoveCursorWithinBounds() {

      ConsoleLineEditor editor = new ConsoleLineEditor();
      TypeText(editor, "abc");

      Press(editor, ConsoleKey.LeftArrow);
      Press(editor, ConsoleKey.LeftArrow);
      Assert.AreEqual(1, editor.CursorPosition);

      Press(editor, ConsoleKey.LeftArrow);
      Press(editor, ConsoleKey.LeftArrow);
      Assert.AreEqual(0, editor.CursorPosition, "must not move before the start");

      Press(editor, ConsoleKey.RightArrow);
      Assert.AreEqual(1, editor.CursorPosition);

      Press(editor, ConsoleKey.End);
      Press(editor, ConsoleKey.RightArrow);
      Assert.AreEqual(3, editor.CursorPosition, "must not move behind the end");
      Assert.AreEqual("abc", editor.Text);
    }

    [TestMethod]
    public void TypingInTheMiddle_InsertsAtCursor() {

      ConsoleLineEditor editor = new ConsoleLineEditor();
      TypeText(editor, "Ad 1 2");

      Press(editor, ConsoleKey.Home);
      Press(editor, ConsoleKey.RightArrow);
      Press(editor, ConsoleKey.RightArrow);
      TypeText(editor, "d");

      Assert.AreEqual("Add 1 2", editor.Text);
      Assert.AreEqual(3, editor.CursorPosition);
    }

    [TestMethod]
    public void HomeAndEnd_JumpToLineBounds() {

      ConsoleLineEditor editor = new ConsoleLineEditor();
      TypeText(editor, "hello");

      Press(editor, ConsoleKey.Home);
      Assert.AreEqual(0, editor.CursorPosition);
      TypeText(editor, ">");
      Assert.AreEqual(">hello", editor.Text);

      Press(editor, ConsoleKey.End);
      Assert.AreEqual(6, editor.CursorPosition);
    }

    [TestMethod]
    public void Backspace_DeletesLeftOfCursor() {

      ConsoleLineEditor editor = new ConsoleLineEditor();
      TypeText(editor, "abcd");

      Press(editor, ConsoleKey.LeftArrow);
      Press(editor, ConsoleKey.Backspace);

      Assert.AreEqual("abd", editor.Text);
      Assert.AreEqual(2, editor.CursorPosition);

      Press(editor, ConsoleKey.Home);
      Press(editor, ConsoleKey.Backspace);

      Assert.AreEqual("abd", editor.Text, "backspace at the start is a no-op");
      Assert.AreEqual(0, editor.CursorPosition);
    }

    [TestMethod]
    public void Delete_DeletesUnderCursor() {

      ConsoleLineEditor editor = new ConsoleLineEditor();
      TypeText(editor, "abcd");

      Press(editor, ConsoleKey.Home);
      Press(editor, ConsoleKey.RightArrow);
      Press(editor, ConsoleKey.Delete);

      Assert.AreEqual("acd", editor.Text);
      Assert.AreEqual(1, editor.CursorPosition);

      Press(editor, ConsoleKey.End);
      Press(editor, ConsoleKey.Delete);

      Assert.AreEqual("acd", editor.Text, "delete at the end is a no-op");
    }

    [TestMethod]
    public void CtrlArrows_JumpWordwise() {

      ConsoleLineEditor editor = new ConsoleLineEditor();
      TypeText(editor, "Greet  name=Bob loud");

      Press(editor, ConsoleKey.LeftArrow, ConsoleModifiers.Control);
      Assert.AreEqual(16, editor.CursorPosition);

      Press(editor, ConsoleKey.LeftArrow, ConsoleModifiers.Control);
      Assert.AreEqual(7, editor.CursorPosition);

      Press(editor, ConsoleKey.LeftArrow, ConsoleModifiers.Control);
      Assert.AreEqual(0, editor.CursorPosition);

      Press(editor, ConsoleKey.RightArrow, ConsoleModifiers.Control);
      Assert.AreEqual(7, editor.CursorPosition);

      Press(editor, ConsoleKey.RightArrow, ConsoleModifiers.Control);
      Press(editor, ConsoleKey.RightArrow, ConsoleModifiers.Control);
      Assert.AreEqual(20, editor.CursorPosition);
    }

    [TestMethod]
    public void CtrlBackspaceAndCtrlDelete_DeleteWordwise() {

      ConsoleLineEditor editor = new ConsoleLineEditor();
      TypeText(editor, "Add 1 2");

      Press(editor, ConsoleKey.Backspace, ConsoleModifiers.Control);
      Assert.AreEqual("Add 1 ", editor.Text);

      Press(editor, ConsoleKey.Home);
      Press(editor, ConsoleKey.Delete, ConsoleModifiers.Control);
      Assert.AreEqual("1 ", editor.Text);
      Assert.AreEqual(0, editor.CursorPosition);
    }

    [TestMethod]
    public void CtrlHomeAndCtrlEnd_DeleteToLineBounds() {

      ConsoleLineEditor editor = new ConsoleLineEditor();
      TypeText(editor, "abcdef");

      Press(editor, ConsoleKey.LeftArrow);
      Press(editor, ConsoleKey.LeftArrow);
      Press(editor, ConsoleKey.End, ConsoleModifiers.Control);
      Assert.AreEqual("abcd", editor.Text);

      Press(editor, ConsoleKey.LeftArrow);
      Press(editor, ConsoleKey.Home, ConsoleModifiers.Control);
      Assert.AreEqual("d", editor.Text);
      Assert.AreEqual(0, editor.CursorPosition);
    }

    [TestMethod]
    public void Insert_TogglesOverwriteMode() {

      ConsoleLineEditor editor = new ConsoleLineEditor();
      TypeText(editor, "abc");

      Press(editor, ConsoleKey.Home);
      Press(editor, ConsoleKey.Insert);
      Assert.IsTrue(editor.OverwriteMode);

      TypeText(editor, "XY");
      Assert.AreEqual("XYc", editor.Text);

      TypeText(editor, "Z1");
      Assert.AreEqual("XYZ1", editor.Text, "overwrite appends at the end");

      Press(editor, ConsoleKey.Insert);
      Press(editor, ConsoleKey.Home);
      TypeText(editor, "_");
      Assert.AreEqual("_XYZ1", editor.Text);
    }

    [TestMethod]
    public void ControlKeys_AreNotProcessed() {

      ConsoleLineEditor editor = new ConsoleLineEditor();
      TypeText(editor, "ab");

      Assert.IsFalse(editor.ProcessKey(new ConsoleKeyInfo('\0', ConsoleKey.F5, false, false, false)));
      Assert.IsFalse(editor.ProcessKey(new ConsoleKeyInfo('\u0007', ConsoleKey.G, false, false, true)));
      Assert.AreEqual("ab", editor.Text);
    }

    [TestMethod]
    public void SetText_PlacesCursorAtEnd() {

      ConsoleLineEditor editor = new ConsoleLineEditor();
      TypeText(editor, "abc");
      Press(editor, ConsoleKey.Home);

      editor.SetText("history entry");

      Assert.AreEqual("history entry", editor.Text);
      Assert.AreEqual(13, editor.CursorPosition);

      editor.SetText(null);
      Assert.AreEqual(string.Empty, editor.Text);
      Assert.AreEqual(0, editor.CursorPosition);
    }

    /// <summary>
    /// Types the given text character by character.
    /// </summary>
    private static void TypeText(ConsoleLineEditor editor, string text) {

      foreach (char character in text) {
        Assert.IsTrue(editor.ProcessKey(new ConsoleKeyInfo(character, ConsoleKey.NoName, false, false, false)));
      }

    }

    /// <summary>
    /// Presses a (non character) key with optional modifiers.
    /// </summary>
    private static void Press(ConsoleLineEditor editor, ConsoleKey key, ConsoleModifiers modifiers = 0) {

      bool shift = ((modifiers & ConsoleModifiers.Shift) != 0);
      bool alt = ((modifiers & ConsoleModifiers.Alt) != 0);
      bool control = ((modifiers & ConsoleModifiers.Control) != 0);

      char keyChar = '\0';

      if (key == ConsoleKey.Backspace) {
        keyChar = '\b';
      }

      Assert.IsTrue(editor.ProcessKey(new ConsoleKeyInfo(keyChar, key, shift, alt, control)));
    }

  }

}
