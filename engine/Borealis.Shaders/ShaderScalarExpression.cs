using System.Globalization;

namespace Borealis.Shaders;

/// <summary>Scalar expressions shared by the pass preprocessor and material render-state evaluation.</summary>
internal static class ShaderScalarExpression
{
	internal static bool Truth( string expression, Dictionary<string, string> defines )
	{
		var value = new Parser( expression, defines, symbols: false ).Run();
		return value.Number is double d && d != 0;
	}

	/// <summary>
	/// A render state's value with combo and feature values: a number, or the name of the constant it picks
	/// (<c>F_X ? NONE : BACK</c>); null when it doesn't evaluate.
	/// </summary>
	public static string Evaluate( string expression, IReadOnlyDictionary<string, int> values, Func<string, float?> materialValues = null, Func<string, bool> stateConstant = null )
	{
		var defines = new Dictionary<string, string>( StringComparer.Ordinal );
		foreach ( var (name, value) in values ) defines[name] = value.ToString( CultureInfo.InvariantCulture );

		try
		{
			var result = new Parser( expression, defines, symbols: true, materialValues: materialValues, stateConstant: stateConstant ).Run();
			return result.Symbol ?? result.Number?.ToString( "R", CultureInfo.InvariantCulture );
		}
		catch ( Exception e ) when ( e is FormatException or OverflowException )
		{
			return null;
		}
	}

	/// <summary>
	/// Whether a condition (an <c>ActiveIf</c>'s) holds with these defines, which may name each other (<c>S_X</c> as
	/// <c>F_X</c>); a combo or feature nothing defines is 0. Null when it doesn't parse.
	/// </summary>
	public static bool? Holds( string expression, IReadOnlyDictionary<string, string> defines )
	{
		try
		{
			return new Parser( expression, new Dictionary<string, string>( defines, StringComparer.Ordinal ), symbols: false ).Run().IsTrue;
		}
		catch ( FormatException )
		{
			return null;
		}
	}

	/// <summary>A value: a number, or (render-state values) a constant's name.</summary>
	readonly record struct Value( double? Number, string Symbol )
	{
		public bool IsTrue => Number is double d ? d != 0 : Symbol is not null;
		public static Value Of( double d ) => new( d, null );
	}

	/// <summary>
	/// Precedence climbing over C's operators. Unknown identifiers are 0, or names when <c>symbols</c>. A define's value is
	/// parsed by a nested parser <paramref name="depth"/> deep: past <see cref="MaxExpansion"/> it's taken as a cycle.
	/// </summary>
	sealed class Parser( string text, Dictionary<string, string> defines, bool symbols, int depth = 0,
		Func<string, float?> materialValues = null, Func<string, bool> stateConstant = null )
	{
		/// <summary>Defines expanded inside one another before an expression counts as expanding without end.</summary>
		public const int MaxExpansion = 32;

		readonly List<string> tokens = Tokenize( text );
		int position;

		public Value Run()
		{
			var value = Ternary();
			if ( position != tokens.Count ) throw new FormatException( $"unexpected {tokens[position]} in {text}" );
			return value;
		}

		string Peek => position < tokens.Count ? tokens[position] : null;

		string Next() => position < tokens.Count ? tokens[position++] : throw new FormatException( $"{text} ends early" );

		static readonly string[][] Levels =
		[
			["||"], ["&&"], ["|"], ["^"], ["&"], ["==", "!="], ["<", ">", "<=", ">="], ["<<", ">>"], ["+", "-"], ["*", "/", "%"],
		];

		Value Ternary()
		{
			var condition = Binary( 0 );
			if ( Peek != "?" ) return condition;
			Next();
			var a = Ternary();
			if ( Next() != ":" ) throw new FormatException( $"no : in {text}" );
			var b = Ternary();
			return condition.IsTrue ? a : b;
		}

		Value Binary( int level )
		{
			if ( level == Levels.Length ) return Unary();
			var left = Binary( level + 1 );
			while ( Peek is { } op && Array.IndexOf( Levels[level], op ) >= 0 )
			{
				Next();
				var right = Binary( level + 1 );
				left = Apply( op, left, right );
			}

			return left;
		}

		static Value Apply( string op, Value a, Value b )
		{
			if ( op == "&&" ) return Value.Of( a.IsTrue && b.IsTrue ? 1 : 0 );
			if ( op == "||" ) return Value.Of( a.IsTrue || b.IsTrue ? 1 : 0 );
			if ( op is "==" or "!=" && (a.Symbol is not null || b.Symbol is not null) ) return Value.Of( (a.Symbol == b.Symbol && a.Number == b.Number) == (op == "==") ? 1 : 0 );
			var x = a.Number ?? 0;
			var y = b.Number ?? 0;
			return Value.Of( op switch
			{
				"|" => (long)x | (long)y,
				"^" => (long)x ^ (long)y,
				"&" => (long)x & (long)y,
				"==" => x == y ? 1 : 0,
				"!=" => x != y ? 1 : 0,
				"<" => x < y ? 1 : 0,
				">" => x > y ? 1 : 0,
				"<=" => x <= y ? 1 : 0,
				">=" => x >= y ? 1 : 0,
				"<<" => (long)x << (int)y,
				">>" => (long)x >> (int)y,
				"+" => x + y,
				"-" => x - y,
				"*" => x * y,
				"/" => y == 0 ? 0 : x / y,
				"%" => y == 0 ? 0 : x % y,
				_ => throw new FormatException( op ),
			} );
		}

		Value Unary()
		{
			var token = Next();
			switch ( token )
			{
				case "!": return Value.Of( Unary().IsTrue ? 0 : 1 );
				case "-": return Value.Of( -(Unary().Number ?? 0) );
				case "+": return Unary();
				case "~": return Value.Of( ~(long)(Unary().Number ?? 0) );
				case "(":
					{
						var inner = Ternary();
						if ( Next() != ")" ) throw new FormatException( $"unbalanced ( in {text}" );
						return inner;
					}
				case "defined":
					{
						var parenthesized = Peek == "(";
						if ( parenthesized ) Next();
						var name = Next();
						if ( parenthesized && Next() != ")" ) throw new FormatException( $"unbalanced defined( in {text}" );
						return Value.Of( defines.ContainsKey( name ) ? 1 : 0 );
					}
			}

			if ( char.IsDigit( token[0] ) || token[0] == '.' ) return Value.Of( Number( token ) );
			if ( token == "true" ) return Value.Of( 1 );
			if ( token == "false" ) return Value.Of( 0 );

			if ( defines.TryGetValue( token, out var definition ) )
			{
				if ( depth >= MaxExpansion ) throw new FormatException( $"{token} expands without end" );
				return new Parser( definition.Length == 0 ? "1" : definition, defines, symbols, depth + 1, materialValues, stateConstant ).Run();
			}

			// A combo or feature that isn't set is 0; any other name in a render state's value is one of its constants
			var combo = token.Length > 2 && token[1] == '_' && token[0] is 'D' or 'S' or 'F';
			if ( symbols && !combo && materialValues is not null )
			{
				if ( stateConstant?.Invoke( token ) == true ) return new Value( null, token );
				if ( materialValues( token ) is { } value && float.IsFinite( value ) ) return Value.Of( value );
				throw new FormatException( $"Unknown or non-finite render-state material parameter: {token}" );
			}

			return symbols && !combo ? new Value( null, token ) : Value.Of( 0 );
		}

		static double Number( string token )
		{
			if ( token.StartsWith( "0x", StringComparison.OrdinalIgnoreCase ) ) return long.Parse( token[2..].TrimEnd( 'u', 'U', 'l', 'L' ), NumberStyles.HexNumber, CultureInfo.InvariantCulture );
			var t = token.TrimEnd( 'u', 'U', 'l', 'L', 'f', 'F' );
			return double.Parse( t, NumberStyles.Float, CultureInfo.InvariantCulture );
		}

		static List<string> Tokenize( string text )
		{
			var tokens = new List<string>();
			int i = 0;
			while ( i < text.Length )
			{
				var c = text[i];
				if ( char.IsWhiteSpace( c ) ) { i++; continue; }
				if ( char.IsLetter( c ) || c == '_' )
				{
					var start = i;
					while ( i < text.Length && (char.IsLetterOrDigit( text[i] ) || text[i] == '_') ) i++;
					tokens.Add( text[start..i] );
					continue;
				}

				if ( char.IsDigit( c ) || (c == '.' && i + 1 < text.Length && char.IsDigit( text[i + 1] )) )
				{
					var start = i;
					while ( i < text.Length && (char.IsLetterOrDigit( text[i] ) || text[i] == '.') ) i++;
					tokens.Add( text[start..i] );
					continue;
				}

				var two = i + 1 < text.Length ? text.Substring( i, 2 ) : null;
				if ( two is "&&" or "||" or "==" or "!=" or "<=" or ">=" or "<<" or ">>" )
				{
					tokens.Add( two );
					i += 2;
					continue;
				}

				tokens.Add( c.ToString() );
				i++;
			}

			return tokens;
		}
	}
}
