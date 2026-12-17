using Borealis.Shaders;
using Borealis.Vulkan;
using System.Collections.Generic;

namespace BorealisTests;

/// <summary>Material scalar expressions resolve to pipeline states without selecting shader variants.</summary>
[TestClass]
public class MaterialRenderStateExpressionTests
{
	[TestMethod]
	public void MaterialCullSelectsStateWithoutChangingCombos()
	{
		var combos = new Dictionary<string, int>();
		foreach ( var (input, expected) in new[] { (0f, CullMode.None), (2f, CullMode.Front), (3f, CullMode.Back) } )
		{
			Assert.IsTrue( RenderStateNames.TryEvaluateMaterial( "CullMode", "CullingMode == 2 ? FRONT : CullingMode == 3 ? BACK : NONE",
				combos, name => name == "CullingMode" ? input : null, out var id, out var variable ) );
			Assert.AreEqual( expected, ShaderPipelineState.Resolve( null, [(id, variable)], null ).Cull );
		}
		Assert.AreEqual( 0, combos.Count );
	}

	[TestMethod]
	public void MaterialBoolsAndCombosCanDriveDepthWrite()
	{
		var combos = new Dictionary<string, int> { ["S_MODE_DEPTH"] = 0 };
		foreach ( var value in new[] { 0f, 1f } )
		{
			Assert.IsTrue( RenderStateNames.TryEvaluateMaterial( "DepthWriteEnable", "S_MODE_DEPTH || ZWrite > 0",
				combos, name => name == "ZWrite" ? value : null, out var id, out var variable ) );
			Assert.AreEqual( value != 0, ShaderPipelineState.Resolve( null, [(id, variable)], null ).DepthWrite );
		}
		combos["S_MODE_DEPTH"] = 1;
		Assert.IsTrue( RenderStateNames.TryEvaluateMaterial( "DepthWriteEnable", "S_MODE_DEPTH || ZWrite > 0",
			combos, name => name == "ZWrite" ? 0f : null, out var depthId, out var depthVariable ) );
		Assert.IsTrue( ShaderPipelineState.Resolve( null, [(depthId, depthVariable)], null ).DepthWrite );
	}

	[TestMethod]
	public void MaterialSlidersPreserveFractionalValues()
	{
		var combos = new Dictionary<string, int>();
		Assert.IsTrue( RenderStateNames.TryEvaluateMaterial( "SlopeScaleDepthBias", "OffsetSlope * 2.0",
			combos, name => name == "OffsetSlope" ? -0.375f : null, out var id, out var variable ) );
		Assert.AreEqual( -0.75f, ShaderPipelineState.Resolve( null, [(id, variable)], null ).DepthBiasSlope );
	}

	[TestMethod]
	public void UnknownAndNonFiniteMaterialValuesFail()
	{
		var combos = new Dictionary<string, int>();
		Assert.IsFalse( RenderStateNames.TryEvaluateMaterial( "CullMode", "Missing ? FRONT : BACK",
			combos, _ => null, out _, out _ ) );
		Assert.IsFalse( RenderStateNames.TryEvaluateMaterial( "SlopeScaleDepthBias", "Offset",
			combos, _ => float.NaN, out _, out _ ) );
	}

	[TestMethod]
	public void ExistingComboExpressionsKeepTheirBehavior()
	{
		var combos = new Dictionary<string, int> { ["F_RENDER_BACKFACES"] = 1 };
		Assert.AreEqual( "NONE", ShaderScalarExpression.Evaluate( "F_RENDER_BACKFACES ? NONE : BACK", combos ) );
		Assert.AreEqual( "0", ShaderScalarExpression.Evaluate( "D_UNSET", combos ) );
		Assert.AreEqual( "3", ShaderScalarExpression.Evaluate( "1 + 2", combos ) );
	}
}
