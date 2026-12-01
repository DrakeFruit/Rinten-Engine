using Editor;
using NativeEngine;
using Rinten;
using Rinten.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace EngineTests;

//Builds the real launcher panel from its shipped folder, testing the on-disk markup and styles
[TestClass]
[DoNotParallelize]
public class LauncherPanelTreeTests
{
	[TestInitialize]
	public void OnPanels()
	{
		ThreadSafe.MarkMainThread();

		EditorBackend.Panels = true;

		Rinten.Engine.GlobalContext.Current.UISystem ??= new UISystem();

		//The launcher reads projects from Config at construction; mount Config separately, Root may exist
		if ( EngineFileSystem.Config is null )
		{
			var game = Environment.GetEnvironmentVariable( EngineEnvironment.Folder );

			if ( game is not null )
			{
				if ( EngineFileSystem.Root is null )
					EngineFileSystem.Initialize( game );

				EngineFileSystem.InitializeConfigFolder();
			}
		}
	}

	//A project on the disk and in the list, for as long as it is held. The launcher shows the list this machine happens to have, and a machine
	//that has never opened anything has none - so the test that asks what a project looks like puts one there itself, and puts back what it found.
	private sealed class AProjectInTheList : IDisposable
	{
		private readonly List<string> folders = new();
		private readonly string before;

		public AProjectInTheList( int count = 1 )
		{
			before = EngineFileSystem.Config.FileExists( "/addons.json" )
				? EngineFileSystem.Config.ReadAllText( "/addons.json" )
				: null;

			var list = new ProjectList();

			for ( var i = 0; i < count; i++ )
			{
				var folder = Path.Combine( Path.GetTempPath(), $"rinten-launcher-{Guid.NewGuid():N}" );

				Directory.CreateDirectory( folder );

				var file = Path.Combine( folder, $"test_project{i}{Project.Extension}" );

				File.WriteAllText( file,
					$"{{ \"Title\": \"Test Project {i}\", \"Type\": \"game\", \"Org\": \"local\", \"Ident\": \"test_project{i}\", \"Schema\": 1 }}" );

				Assert.IsNotNull( list.TryAddFromFile( file ), $"the test's own project does not load: {file}" );

				folders.Add( folder );
			}

			list.SaveList();
		}

		public string Folder => folders[0];

		public void Dispose()
		{
			if ( before is null ) EngineFileSystem.Config.DeleteFile( "/addons.json" );
			else EngineFileSystem.Config.WriteAllText( "/addons.json", before );

			foreach ( var folder in folders )
			{
				try { Directory.Delete( folder, true ); } catch ( IOException ) { }
			}
		}
	}

	//The launcher's panel, out of the binary beside the engine.
	private static Panel Build( out RootPanel root, int width = 940, int height = 620 )
	{
		var game = Environment.GetEnvironmentVariable( EngineEnvironment.Folder );

		Assert.IsNotNull( game, $"{EngineEnvironment.Folder} is not set" );

		var dll = Path.Combine( game, "Rinten.dll" );

		Assert.IsTrue( File.Exists( dll ), $"the launcher is not built: {dll}" );

		var assembly = Assembly.LoadFrom( dll );
		var type = assembly.GetType( "Editor.LauncherPanel" );

		Assert.IsNotNull( type, "the launcher's panel is not in its binary" );

		var panel = (Panel)Activator.CreateInstance( type );

		EditorStyles.Apply( panel, "LauncherPanel.razor.scss" );

		root = new UiWindowRoot();
		root.AddChild( panel );

		//Advance the panel clock a second in 0.1s steps so build, layout and card animations complete
		for ( var i = 0; i < 12; i++ )
		{
			PanelRealTime.TimeDelta = 0.1;
			PanelRealTime.TimeNow += 0.1;

			root.TickInternal();
			root.PreLayout( new Rect( 0, 0, width, height ) );
			root.CalculateLayout();
			root.PostLayout();
		}

		return panel;
	}

	//Winds the clock on a window that is already built, so a change made to the panel is laid out and animated the way a running launcher would.
	private static void Tick( RootPanel root, Panel panel, int frames = 12, int width = 940, int height = 620 )
	{
		for ( var i = 0; i < frames; i++ )
		{
			PanelRealTime.TimeDelta = 0.1;
			PanelRealTime.TimeNow += 0.1;

			panel.StateHasChanged();

			root.TickInternal();
			root.PreLayout( new Rect( 0, 0, width, height ) );
			root.CalculateLayout();
			root.PostLayout();
		}
	}

	//Clicks through the projects tab to the new-project form, pressing rather than setting pages
	private static void OpenSetup( RootPanel root, Panel panel )
	{
		var add = panel.Descendants.FirstOrDefault( x => x.HasClass( "add" ) );

		Assert.IsNotNull( add, "the projects page has no card for making one" );

		add.CreateEvent( "onclick" );
		Tick( root, panel );

		//Not the first tile: that one is "a project already on this machine", which opens a folder dialog rather than the form.
		var tile = panel.Descendants.FirstOrDefault( x => x.HasClass( "type" ) && !x.HasClass( "existing" ) );

		Assert.IsNotNull( tile, "nothing on the tiles page says what a new project could be" );

		tile.CreateEvent( "onclick" );
		Tick( root, panel );
	}

	//A panel with that class that is not on its way out - a page left behind is deleted next frame.
	private static Panel Showing( Panel panel, string cls ) =>
		panel.Descendants.FirstOrDefault( x => x.HasClass( cls ) && !x.IsDeleting && x.IsVisible );

	//The tree, as somebody looking at a broken window would want it.
	private static string Describe( Panel panel, int depth = 0 )
	{
		var text = new StringBuilder();
		var rect = panel.Box.Rect;
		var words = panel is Rinten.UI.Label label && !string.IsNullOrEmpty( label.Text ) ? $" \"{label.Text}\"" : "";

		text.AppendLine( $"{new string( ' ', depth * 2 )}{panel.ElementName} [{panel.Classes}]{words} " +
			$"{rect.Left:F0},{rect.Top:F0} {rect.Width:F0}x{rect.Height:F0} " +
			$"{( panel.IsVisible ? "" : "hidden " )}op:{panel.ComputedStyle?.Opacity:F2}" );

		foreach ( var child in panel.Children ) text.Append( Describe( child, depth + 1 ) );

		return text.ToString();
	}

	//The rows down the side - the two tabs and the quieter rows under them - are there and have a size.
	[TestMethod]
	public void TheSideHasItsRows()
	{
		var panel = Build( out _ );

		var tabs = panel.Descendants.Where( x => x.HasClass( "tab" ) ).ToList();
		var links = panel.Descendants.Where( x => x.HasClass( "link" ) ).ToList();

		Assert.AreEqual( 2, tabs.Count, $"the side has {tabs.Count} tabs\n{Describe( panel )}" );
		Assert.IsTrue( links.Count >= 2, $"the side has {links.Count} rows under them\n{Describe( panel )}" );

		foreach ( var row in tabs.Concat( links ) )
		{
			Assert.IsTrue( row.Box.Rect.Width > 1 && row.Box.Rect.Height > 1,
				$"a row down the side has no size: {row.Box.Rect}\n{Describe( panel )}" );

			Assert.IsTrue( row.IsVisible, $"a row down the side is not visible\n{Describe( panel )}" );
		}
	}

	//The tabs switch the page: the engines, and the projects back again.
	[TestMethod]
	public void TheTabsChangeThePage()
	{
		var panel = Build( out var root );

		var tabs = panel.Descendants.Where( x => x.HasClass( "tab" ) ).ToList();

		Assert.AreEqual( 2, tabs.Count, $"the side has {tabs.Count} tabs\n{Describe( panel )}" );

		Assert.IsTrue( tabs[0].HasClass( "on" ), $"the launcher opens on neither tab\n{Describe( panel )}" );

		tabs[1].CreateEvent( "onclick" );
		Tick( root, panel );

		Assert.IsNotNull( Showing( panel, "releases" ),
			$"pressing the second tab did not bring up the engines\n{Describe( panel )}" );

		Assert.IsNull( Showing( panel, "projects" ),
			$"the projects are still on the screen under the engines\n{Describe( panel )}" );

		//And back, which is the same press on the other one.
		panel.Descendants.First( x => x.HasClass( "tab" ) ).CreateEvent( "onclick" );
		Tick( root, panel );

		Assert.IsNotNull( Showing( panel, "projects" ),
			$"pressing the first tab did not bring the projects back\n{Describe( panel )}" );
	}

	//A project in the list is a card in the window, with a size, visible, and not left transparent by an animation that never ran.
	[TestMethod]
	public void EveryProjectIsACard()
	{
		using var seeded = new AProjectInTheList();

		var panel = Build( out _ );

		var cards = panel.Descendants.Where( x => x.HasClass( "card" ) ).ToList();

		//One project was put in the list above, so there is one card at least - and what
		//matters is that a project the launcher counted is a card somebody can see.
		if ( cards.Count == 0 ) Assert.Fail( $"no cards in the list\n{Describe( panel )}" );

		foreach ( var card in cards )
		{
			Assert.IsTrue( card.Box.Rect.Height > 1,
				$"a project's card has no height: {card.Box.Rect}\n{Describe( panel )}" );

			Assert.IsTrue( card.IsVisible, $"a project's card is not visible\n{Describe( panel )}" );

			Assert.IsTrue( card.ComputedStyle?.Opacity > 0.01f,
				$"a project's card is invisible: opacity {card.ComputedStyle?.Opacity}\n{Describe( panel )}" );
		}
	}

	//Every label in the launcher has a drawn text texture, not just a size in the layout
	[TestMethod]
	public void EveryLabelHasSomethingToDraw()
	{
		var panel = Build( out var root );

		var missing = new StringBuilder();
		var labels = 0;
		var pictured = 0;

		foreach ( var label in panel.Descendants.OfType<Rinten.UI.Label>() )
		{
			if ( string.IsNullOrEmpty( label.Text ) ) continue;
			if ( !label.IsVisible ) continue;

			labels++;

			if ( label._textBlock?.FinishedTexture() is not null )
			{
				pictured++;
				continue;
			}

			missing.AppendLine( $"  \"{label.Text}\" [{label.Classes}] {label.Box.Rect} " +
				$"font {label.ComputedStyle?.FontFamily} {label.ComputedStyle?.FontSize}" );
		}

		Assert.AreEqual( labels, pictured,
			$"{labels - pictured} of {labels} labels have no picture to draw:\n{missing}" );
	}

	//Final colours match the sheet, i.e. hover transitions get stepped instead of staying black
	[TestMethod]
	public void TheColoursAreTheOnesTheSheetAsksFor()
	{
		var panel = Build( out var root );

		foreach ( var label in panel.Descendants.Where( x => x.HasClass( "label" ) ) )
		{
			var colour = label.ComputedStyle?.FontColor ?? Color.Black;

			Assert.IsTrue( colour.r > 0.2f && colour.a > 0.2f,
				$"a row down the side is painted {colour} - it fades on hover, and the fade never ran" );
		}

		//The buttons that make a project live on the third page of the tab.
		OpenSetup( root, panel );

		var primary = panel.Descendants.FirstOrDefault( x => x.HasClass( "primary" ) );
		var ghost = panel.Descendants.FirstOrDefault( x => x.HasClass( "ghost" ) );

		Assert.IsNotNull( primary );
		Assert.IsNotNull( ghost );

		var background = primary.ComputedStyle?.BackgroundColor ?? Color.Transparent;
		var plain = ghost.ComputedStyle?.BackgroundColor ?? Color.Transparent;

		//Which colour it is is the sheet's business - the design has moved it from blue to green once already. What is worth a test is that it has one
		//at all and that it is not the same surface every other button has: the one thing on the screen that does something is supposed to look like it.
		Assert.IsTrue( background.a > 0.5f,
			$"the button people press to make a project is painted {background}" );

		Assert.IsTrue( background != plain,
			"the button people press to make a project looks like every other button" );
	}

	//The line under the list says either what happened or how many projects are above it, and it is
	//one height whichever it is: an answer arriving must not shove every card down the page.
	[TestMethod]
	public void AnAnswerDoesNotMoveTheCards()
	{
		using var seeded = new AProjectInTheList();

		var panel = Build( out var root );

		var line = panel.Descendants.FirstOrDefault( x => x.HasClass( "status" ) && x.HasClass( "answer" ) );

		Assert.IsNotNull( line, $"the projects page has no answer line\n{Describe( panel )}" );

		var top = panel.Descendants.First( x => x.HasClass( "card" ) ).Box.Rect.Top;
		var height = line.Box.Rect.Height;

		Assert.IsTrue( height > 1, $"the answer line has no height: {line.Box.Rect}" );
		Assert.IsFalse( line.HasClass( "saying" ), $"the answer line is already saying something\n{Describe( panel )}" );

		var notify = panel.GetType().GetMethod( "Notify", BindingFlags.Instance | BindingFlags.NonPublic );

		Assert.IsNotNull( notify, "the launcher has no way to say what happened" );

		notify.Invoke( panel, [ "Path copied.", false ] );
		Tick( root, panel );

		var saying = panel.Descendants.FirstOrDefault( x => x.HasClass( "status" ) && x.HasClass( "saying" ) );

		Assert.IsNotNull( saying, $"the answer did not arrive\n{Describe( panel )}" );

		Assert.AreEqual( height, saying.Box.Rect.Height, 0.5f,
			$"the answer line changed height: {height} to {saying.Box.Rect.Height}\n{Describe( panel )}" );

		Assert.AreEqual( top, panel.Descendants.First( x => x.HasClass( "card" ) ).Box.Rect.Top, 0.5f,
			$"an answer moved the cards down the page\n{Describe( panel )}" );
	}

	//Every control that answers the pointer is also a Tab stop - a launcher that can only be used with a
	//mouse is a known defect, and this is the line that keeps it from coming back.
	[TestMethod]
	public void EveryControlCanBeReachedByTheKeyboard()
	{
		using var seeded = new AProjectInTheList();

		var panel = Build( out _ );

		var controls = panel.Descendants.Where( x =>
			( x.HasClass( "nav" ) || x.HasClass( "square" ) || x.HasClass( "card" )
			|| x.HasClass( "channel" ) || x.HasClass( "button" ) || x.HasClass( "type" )
			|| x.HasClass( "check" ) || x.HasClass( "source" ) || x.HasClass( "link" )
			|| x.HasClass( "pin" ) )
			&& !x.HasClass( "off" ) && !x.HasClass( "porting" ) ).ToList();

		Assert.IsTrue( controls.Count > 0, $"the launcher has no controls at all\n{Describe( panel )}" );

		foreach ( var control in controls )
		{
			Assert.IsTrue( control.AcceptsFocus,
				$"{control.ElementName} [{control.Classes}] cannot be reached with Tab\n{Describe( panel )}" );
		}
	}

	//The Tab order is the order the eye reads: across a row before down to the next one. The list is drawn in
	//two columns, so the tree holds the cards down the left and then down the right; the numbers have to put
	//them back in reading order or Tab walks down a column and comes back up the next.
	[TestMethod]
	public void TabFollowsTheCardsAcrossTheRow()
	{
		using var seeded = new AProjectInTheList( 4 );

		var panel = Build( out _ );

		var cards = panel.Descendants.Where( x => x.HasClass( "card" ) && !x.HasClass( "near" ) ).ToList();

		Assert.IsTrue( cards.Count >= 4,
			$"the list has {cards.Count} cards, not the four it was given\n{Describe( panel )}" );

		//Left to right within a row, and only then down: the order somebody reading the grid would point at.
		var byEye = cards
			.OrderBy( x => Math.Round( x.Box.Rect.Top / 4f ) )
			.ThenBy( x => x.Box.Rect.Left )
			.ToList();

		var byTab = cards.OrderBy( x => x.TabIndex ).ToList();

		CollectionAssert.AreEqual( byEye, byTab,
			$"Tab does not follow the row\n{Describe( panel )}" );
	}

	//Which page the launcher is showing, read from the panel itself rather than guessed from what is drawn:
	//a page left behind can still be in the tree for a frame while it slides out.
	private static string PageOf( Panel panel )
	{
		var property = panel.GetType().GetProperty( "Showing", BindingFlags.Instance | BindingFlags.NonPublic );

		return property?.GetValue( panel )?.ToString() ?? "?";
	}

	//Escape in the new-project form drops the caret before it leaves the page: the first press must not erase
	//what was typed, and the second one still goes back.
	[TestMethod]
	public void EscapeLeavesTheFormWithoutErasingIt()
	{
		var panel = Build( out var root );

		OpenSetup( root, panel );

		var field = panel.Descendants.FirstOrDefault( x => x.HasClass( "input" ) ) as TextField;

		Assert.IsNotNull( field, $"the form has no field to type in\n{Describe( panel )}" );

		field.Focus();
		Tick( root, panel );

		var before = field.Value;

		Assert.IsFalse( string.IsNullOrEmpty( before ),
			$"the form's first field starts empty, so there is nothing to lose\n{Describe( panel )}" );

		field.OnButtonTyped( new ButtonEvent( ButtonCode.KEY_ESCAPE, true, KeyboardModifiers.None ) );
		Tick( root, panel );

		Assert.AreEqual( before, field.Value,
			$"escape erased the field instead of leaving it\n{Describe( panel )}" );

		//Still on the form: leaving is the second press, not the first.
		Assert.AreEqual( "Setup", PageOf( panel ),
			$"one escape left the form\n{Describe( panel )}" );

		panel.OnButtonTyped( new ButtonEvent( ButtonCode.KEY_ESCAPE, true, KeyboardModifiers.None ) );
		Tick( root, panel, 40 );

		Assert.AreEqual( "Types", PageOf( panel ),
			$"the second escape did not leave the form\n{Describe( panel )}" );
	}

	//The engine is changed from the chip that names it, not from a square four actions away.
	[TestMethod]
	public void TheEngineIsChangedFromItsChip()
	{
		using var seeded = new AProjectInTheList();

		var panel = Build( out var root );

		var chip = panel.Descendants.FirstOrDefault( x => x.HasClass( "pin" ) );

		Assert.IsNotNull( chip, $"the card does not say which engine opens it\n{Describe( panel )}" );

		Assert.IsTrue( chip.AcceptsFocus,
			$"the engine chip cannot be reached with Tab\n{Describe( panel )}" );

		chip.CreateEvent( "onclick" );
		Tick( root, panel );

		Assert.IsNotNull( panel.Descendants.FirstOrDefault( x => x.HasClass( "engines" ) && !x.IsDeleting ),
			$"pressing the engine chip did not offer the engines\n{Describe( panel )}" );

		Assert.IsNotNull( panel.Descendants.FirstOrDefault( x => x.HasClass( "channel" ) && x.HasClass( "on" ) ),
			$"the picker does not say which engine is current\n{Describe( panel )}" );
	}

	//The engines page is forty-nine releases wide and half of them are pre-releases: it opens filtered,
	//and the filter is the same three chips the project picker uses rather than a second vocabulary.
	[TestMethod]
	public void TheEnginesPageOpensFiltered()
	{
		var panel = Build( out var root );

		panel.Descendants.Where( x => x.HasClass( "tab" ) ).ToList()[1].CreateEvent( "onclick" );
		Tick( root, panel );

		var filters = panel.Descendants.FirstOrDefault( x => x.HasClass( "filters" ) );

		Assert.IsNotNull( filters, $"the engines page has no way to narrow the list\n{Describe( panel )}" );

		var chips = panel.Descendants.Where( x => x.HasClass( "channel" ) ).ToList();

		Assert.IsTrue( chips.Count >= 3,
			$"the filter offers {chips.Count} choices, not all, stable and dev\n{Describe( panel )}" );

		Assert.IsTrue( chips.Any( x => x.HasClass( "on" ) ),
			$"none of the filters is chosen, so the list says nothing about what it is showing\n{Describe( panel )}" );
	}

	//The lesser verbs are folded under the card rather than holding three square-widths of every card open.
	[TestMethod]
	public void TheCardsVerbsFoldOutUnderIt()
	{
		using var seeded = new AProjectInTheList();

		var panel = Build( out var root );

		var card = panel.Descendants.First( x => x.HasClass( "card" ) );
		var squares = card.Descendants.Where( x => x.HasClass( "square" ) ).ToList();

		Assert.IsTrue( squares.Count <= 2,
			$"the resting card still carries {squares.Count} squares\n{Describe( panel )}" );

		Assert.IsNull( panel.Descendants.FirstOrDefault( x => x.HasClass( "card-menu" ) ),
			$"a card's menu is open before anybody asked for it\n{Describe( panel )}" );

		var more = squares.FirstOrDefault();

		Assert.IsNotNull( more, $"the card has no way to reach its other actions\n{Describe( panel )}" );

		more.CreateEvent( "onclick" );
		Tick( root, panel );

		var menu = panel.Descendants.FirstOrDefault( x => x.HasClass( "card-menu" ) );

		Assert.IsNotNull( menu, $"pressing more did not fold the actions out\n{Describe( panel )}" );

		Assert.AreEqual( 3, menu.Descendants.Count( x => x.HasClass( "channel" ) ),
			$"the folded row does not hold the three actions\n{Describe( panel )}" );
	}

	//The window answers the keys it prints in the side: Ctrl+N makes, Ctrl+Tab crosses to the engines,
	//Escape comes back.
	[TestMethod]
	public void TheWindowAnswersItsKeys()
	{
		var panel = Build( out var root );

		panel.OnButtonTyped( new ButtonEvent( ButtonCode.KEY_N, true, KeyboardModifiers.Ctrl ) );
		Tick( root, panel );

		Assert.AreEqual( "Types", PageOf( panel ),
			$"Ctrl+N did not open the form\n{Describe( panel )}" );

		panel.OnButtonTyped( new ButtonEvent( ButtonCode.KEY_TAB, true, KeyboardModifiers.Ctrl ) );
		Tick( root, panel );

		Assert.IsNotNull( Showing( panel, "releases" ),
			$"Ctrl+Tab did not cross to the engines\n{Describe( panel )}" );

		panel.OnButtonTyped( new ButtonEvent( ButtonCode.KEY_ESCAPE, true, KeyboardModifiers.None ) );
		Tick( root, panel );

		Assert.IsNotNull( Showing( panel, "projects" ),
			$"Escape did not come back from the engines\n{Describe( panel )}" );
	}

	//Two controls with the same Tab number are one control as far as Tab is concerned: the second can
	//never be reached by moving forward from the first, and which one wins depends on tree order.
	[TestMethod]
	public void EveryControlHasItsOwnPlaceInTheTabOrder()
	{
		using var seeded = new AProjectInTheList( 4 );

		var panel = Build( out _ );

		var shared = panel.Descendants
			.Where( x => x.AcceptsFocus && x.TabIndex > 0 )
			.GroupBy( x => x.TabIndex )
			.Where( group => group.Count() > 1 )
			.Select( group => $"{group.Key}: " + string.Join( ", ", group.Select( x => $"{x.ElementName}[{x.Classes}]" ) ) )
			.ToList();

		Assert.AreEqual( 0, shared.Count,
			$"controls share a Tab number:\n{string.Join( "\n", shared )}\n{Describe( panel )}" );
	}

	//Tab is the launcher's advertised way through the list, and the field it focuses at launch used to
	//eat it: the caret sat in the search and Tab did nothing. Ctrl+N was swallowed the same way.
	[TestMethod]
	public void TabAndCtrlNWorkFromTheSearchField()
	{
		var panel = Build( out var root );

		var search = panel.Descendants.First( x => x.HasClass( "search" ) );

		search.Focus();
		Tick( root, panel );

		//Tab must reach the window, which is what moves focus; a letter must stay in the field.
		var tab = new ButtonEvent( ButtonCode.KEY_TAB, true, KeyboardModifiers.None );
		search.OnButtonTyped( tab );

		Assert.IsFalse( tab.StopPropagation,
			$"the search field swallowed Tab, so the list cannot be reached from where the launcher starts\n{Describe( panel )}" );

		var letter = new ButtonEvent( ButtonCode.KEY_A, true, KeyboardModifiers.None );
		search.OnButtonTyped( letter );

		Assert.IsTrue( letter.StopPropagation,
			$"the search field let a letter through to the window's shortcuts\n{Describe( panel )}" );

		search.OnButtonTyped( new ButtonEvent( ButtonCode.KEY_N, true, KeyboardModifiers.Ctrl ) );
		Tick( root, panel );

		Assert.AreEqual( "Types", PageOf( panel ),
			$"Ctrl+N was swallowed by the search field\n{Describe( panel )}" );
	}

	//A project pinned to an engine that is not installed must not open with another one quietly: the
	//question is asked while the launcher is still on screen to ask it.
	[TestMethod]
	public void AMissingPinAsksBeforeOpening()
	{
		using var seeded = new AProjectInTheList();

		File.WriteAllText( Path.Combine( seeded.Folder, ".rinten-engine" ), "0.0.0-not-installed" );

		var panel = Build( out var root );

		var card = panel.Descendants.First( x => x.HasClass( "card" ) );

		card.CreateEvent( "onclick" );
		Tick( root, panel );

		var anyway = panel.Descendants.FirstOrDefault( x =>
			x.HasClass( "button" ) && x.HasClass( "danger" ) && !x.IsDeleting && x.IsVisible );

		Assert.IsNotNull( anyway,
			$"the launcher opened a project pinned to a missing engine without asking\n{Describe( panel )}" );

		anyway.CreateEvent( "onclick" );
		Tick( root, panel );

		Assert.IsNull( panel.Descendants.FirstOrDefault( x =>
				x.HasClass( "button" ) && x.HasClass( "danger" ) && !x.IsDeleting && x.IsVisible ),
			$"the question stayed after it was answered\n{Describe( panel )}" );
	}

	//The caret starts in the search, and Escape there belongs to what is open - the menu, the engine
	//picker, the pin question - not to the filter in the field.
	[TestMethod]
	public void EscapeClosesWhatIsOpenFromTheSearchField()
	{
		using var seeded = new AProjectInTheList();

		File.WriteAllText( Path.Combine( seeded.Folder, ".rinten-engine" ), "0.0.0-not-installed" );

		var panel = Build( out var root );

		var search = panel.Descendants.First( x => x.HasClass( "search" ) );

		search.Focus();
		Tick( root, panel );

		var more = panel.Descendants.First( x => x.HasClass( "card" ) ).Descendants
			.First( x => x.HasClass( "square" ) );

		more.CreateEvent( "onclick" );
		Tick( root, panel );

		Assert.IsNotNull( Showing( panel, "card-menu" ),
			$"the card menu did not open\n{Describe( panel )}" );

		search.OnButtonTyped( new ButtonEvent( ButtonCode.KEY_ESCAPE, true, KeyboardModifiers.None ) );
		Tick( root, panel );

		Assert.IsNull( Showing( panel, "card-menu" ),
			$"Escape in the search field did not close the menu\n{Describe( panel )}" );

		//The same key answers the pin question, which is the other thing that stops the list.
		panel.Descendants.First( x => x.HasClass( "card" ) ).CreateEvent( "onclick" );
		Tick( root, panel );

		Assert.IsNotNull( panel.Descendants.FirstOrDefault( x => x.HasClass( "danger" ) && x.IsVisible && !x.IsDeleting ),
			$"the missing pin did not ask\n{Describe( panel )}" );

		search.OnButtonTyped( new ButtonEvent( ButtonCode.KEY_ESCAPE, true, KeyboardModifiers.None ) );
		Tick( root, panel );

		Assert.IsNull( panel.Descendants.FirstOrDefault( x => x.HasClass( "danger" ) && x.IsVisible && !x.IsDeleting ),
			$"Escape did not answer the pin question\n{Describe( panel )}" );
	}

	//The icons are elements with a name in them, in the family the icons are in.
	[TestMethod]
	public void TheIconsAskForTheIconFont()
	{
		var panel = Build( out _ );

		var icons = panel.Descendants.Where( x => x.ElementName == "i" ).ToList();

		Assert.IsTrue( icons.Count > 0, $"the launcher has no icons at all\n{Describe( panel )}" );

		foreach ( var icon in icons )
		{
			Assert.AreEqual( "Material Icons", icon.ComputedStyle?.FontFamily,
				$"an icon is not asking for the icon font\n{Describe( panel )}" );

			Assert.IsTrue( icon.Box.Rect.Width > 1,
				$"an icon has no width: {icon.Box.Rect}\n{Describe( panel )}" );
		}
	}
}
