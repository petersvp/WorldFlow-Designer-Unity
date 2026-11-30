#include "Packages/com.pidev.worldflow/Resources/wfNoiseFlowLib/NFLMath.hlsl"
#include "Packages/com.pidev.worldflow/Resources/wfNoiseFlowLib/NFLSources.hlsl"
#include "Packages/com.pidev.worldflow/Resources/wfNoiseFlowLib/NFLMixing.hlsl"
#include "Packages/com.pidev.worldflow/Resources/wfNoiseFlowLib/NFLFilters.hlsl"
#include "Packages/com.pidev.worldflow/Resources/wfNoiseFlowLib/NFLFractal.hlsl"
#include "Packages/com.pidev.worldflow/Resources/wfNoiseFlowLib/NFLColor.hlsl"

#define NFL_REG_OP_CONSTANT 1u
#define NFL_REG_OP_ADD 10u
#define NFL_REG_OP_SUBTRACT 11u
#define NFL_REG_OP_MULTIPLY 12u
#define NFL_REG_OP_DIVIDE 13u
#define NFL_REG_OP_MODULUS 110u
#define NFL_REG_OP_MIN 14u
#define NFL_REG_OP_MAX 15u
#define NFL_REG_OP_ABS 16u
#define NFL_REG_OP_POW 17u
#define NFL_REG_OP_SIN 18u
#define NFL_REG_OP_COS 19u
#define NFL_REG_OP_TAN 20u
#define NFL_REG_OP_ASIN 21u
#define NFL_REG_OP_ACOS 22u
#define NFL_REG_OP_ATAN 23u
#define NFL_REG_OP_BLEND 30u
#define NFL_REG_OP_SELECT 31u
#define NFL_REG_OP_CLAMP 50u
#define NFL_REG_OP_BIAS 51u
#define NFL_REG_OP_GAIN 52u
#define NFL_REG_OP_TIERS 53u
#define NFL_REG_OP_SMOOTH_TIERS 54u
#define NFL_REG_OP_TERRACING 111u
#define NFL_REG_OP_BROADCAST_VECTOR3 112u
#define NFL_REG_OP_SIGMOID 55u
#define NFL_REG_OP_RADIAL 56u
#define NFL_REG_OP_COORDINATE_X 57u
#define NFL_REG_OP_COORDINATE_Y 58u
#define NFL_REG_OP_COORDINATE_Z 59u
#define NFL_REG_OP_DERIVATIVE_X 60u
#define NFL_REG_OP_DERIVATIVE_Y 61u
#define NFL_REG_OP_DERIVATIVE_Z 62u
#define NFL_REG_OP_BASIS_VALUE 70u
#define NFL_REG_OP_BASIS_GRADIENT 71u
#define NFL_REG_OP_BASIS_SIMPLEX 72u
#define NFL_REG_OP_BASIS_CELLULAR 73u
#define NFL_REG_OP_NOISE_3D 74u
#define NFL_REG_OP_FRACTAL 75u
#define NFL_REG_OP_RANDOMIZE 76u
#define NFL_REG_OP_STEP 77u
#define NFL_REG_OP_LINEAR_STEP 78u
#define NFL_REG_OP_SMOOTH_STEP 79u
#define NFL_REG_OP_SMOOTHER_STEP 80u
#define NFL_REG_OP_CURVE_SECTION 81u
#define NFL_REG_OP_HEX_TILE 82u
#define NFL_REG_OP_HEX_BUMP 83u
#define NFL_REG_OP_SEEDER 84u
#define NFL_REG_OP_EXTRACT_RED 91u
#define NFL_REG_OP_EXTRACT_GREEN 92u
#define NFL_REG_OP_EXTRACT_BLUE 93u
#define NFL_REG_OP_EXTRACT_ALPHA 94u
#define NFL_REG_OP_GRAYSCALE 95u
#define NFL_REG_OP_COMBINE_RGBA 96u
#define NFL_REG_OP_COMBINE_HSVA 97u
#define NFL_REG_OP_BASIS_GRADVAL 98u
#define NFL_REG_OP_POSITION 100u
#define NFL_REG_OP_SCALE_DOMAIN_POSITION 101u
#define NFL_REG_OP_SCALE_X_POSITION 102u
#define NFL_REG_OP_SCALE_Y_POSITION 103u
#define NFL_REG_OP_SCALE_Z_POSITION 104u
#define NFL_REG_OP_TRANSLATE_DOMAIN_POSITION 105u
#define NFL_REG_OP_TRANSLATE_X_POSITION 106u
#define NFL_REG_OP_TRANSLATE_Y_POSITION 107u
#define NFL_REG_OP_TRANSLATE_Z_POSITION 108u
#define NFL_REG_OP_ROTATE_DOMAIN_POSITION 109u

#define NFL_REG_READ(index) _RegisterValues[registerBase + _RegisterOperands[(uint)command.z + (index)]]

uint NFLRegisterSeed(float seedValue)
{
    return asuint((int)round(seedValue));
}

StructuredBuffer<float4> _RegisterInstructions;
StructuredBuffer<float4> _RegisterParameters;
StructuredBuffer<uint> _RegisterOperands;
StructuredBuffer<float4> _RegisterPrograms;
RWStructuredBuffer<float4> _RegisterValues;
uint _RegisterStride;

float4 EvaluateRegisterProgram(uint programIndex, float3 position, uint dimension,
    uint sampleIndex)
{
    float4 program = _RegisterPrograms[programIndex];
    uint instruction = (uint)program.x;
    uint instructionEnd = instruction + (uint)program.y;
    uint registerBase = sampleIndex * _RegisterStride;
    uint outputRegister = (uint)program.z;

    [branch] if (instructionEnd == instruction) return float4(0.5, 0.0, 0.5, 1.0);

    [loop] while (instruction < instructionEnd)
    {
        uint instructionIndex = instruction++;
        float4 command = _RegisterInstructions[instructionIndex];
        float4 parameters = _RegisterParameters[instructionIndex];
        uint opcode = (uint)command.x;
        uint destination = (uint)command.y;
        float4 a, b, c, d, e;
        float3 scaledPosition;

        switch (opcode)
        {
            case NFL_REG_OP_CONSTANT:
                _RegisterValues[registerBase + destination] = parameters;
                break;
            case NFL_REG_OP_POSITION:
                _RegisterValues[registerBase + destination] = float4(position, 0.0);
                break;
            case NFL_REG_OP_ADD:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = NFLAdd(a, b); break;
            case NFL_REG_OP_SUBTRACT:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = NFLSubtract(a, b); break;
            case NFL_REG_OP_MULTIPLY:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = NFLMultiply(a, b); break;
            case NFL_REG_OP_DIVIDE:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = NFLDivide(a, b); break;
            case NFL_REG_OP_MODULUS:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = NFLModulus(a.x, b.x); break;
            case NFL_REG_OP_MIN:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = NFLMin(a, b); break;
            case NFL_REG_OP_MAX:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = NFLMax(a, b); break;
            case NFL_REG_OP_ABS: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = NFLAbs(a); break;
            case NFL_REG_OP_POW: a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); _RegisterValues[registerBase + destination] = NFLPow(a, b); break;
            case NFL_REG_OP_SIN: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = NFLSin(a); break;
            case NFL_REG_OP_COS: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = NFLCos(a); break;
            case NFL_REG_OP_TAN: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = NFLTan(a); break;
            case NFL_REG_OP_ASIN: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = NFLASin(a); break;
            case NFL_REG_OP_ACOS: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = NFLACos(a); break;
            case NFL_REG_OP_ATAN: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = NFLATan(a); break;
            case NFL_REG_OP_BLEND:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u);
                _RegisterValues[registerBase + destination] = NFLBlend(a, b, c.x); break;
            case NFL_REG_OP_SELECT:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u);
                d = NFL_REG_READ(3u); e = NFL_REG_READ(4u);
                _RegisterValues[registerBase + destination] = NFLSelect(a, b, c.x, d.x, e.x); break;
            case NFL_REG_OP_CLAMP:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u);
                _RegisterValues[registerBase + destination] = NFLClamp(a.x, b.x, c.x); break;
            case NFL_REG_OP_BIAS: a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); _RegisterValues[registerBase + destination] = NFLBias(b.x, a.x); break;
            case NFL_REG_OP_GAIN: a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); _RegisterValues[registerBase + destination] = NFLGain(b.x, a.x); break;
            case NFL_REG_OP_TIERS: a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); _RegisterValues[registerBase + destination] = NFLTiers(a.x, b.x); break;
            case NFL_REG_OP_SMOOTH_TIERS: a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); _RegisterValues[registerBase + destination] = NFLSmoothTiers(a.x, b.x); break;
            case NFL_REG_OP_TERRACING:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u);
                _RegisterValues[registerBase + destination] = NFLTerracing(a.x, b.x, c.x); break;
            case NFL_REG_OP_BROADCAST_VECTOR3:
                a = NFL_REG_READ(0u);
                _RegisterValues[registerBase + destination] = float4(a.x, a.x, a.x, 0.0); break;
            case NFL_REG_OP_SIGMOID: a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u); _RegisterValues[registerBase + destination] = NFLSigmoid(a.x, b.x, c.x); break;
            case NFL_REG_OP_RADIAL:
                a = NFL_REG_READ(0u);
                _RegisterValues[registerBase + destination] = dimension == 2u ? NFLRadial2D(a.xy) : NFLRadial3D(a.xyz); break;
            case NFL_REG_OP_COORDINATE_X: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = a.x; break;
            case NFL_REG_OP_COORDINATE_Y: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = a.y; break;
            case NFL_REG_OP_COORDINATE_Z: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = dimension == 2u ? 0.0 : a.z; break;
            case NFL_REG_OP_DERIVATIVE_X:
            case NFL_REG_OP_DERIVATIVE_Y:
            case NFL_REG_OP_DERIVATIVE_Z:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u);
                _RegisterValues[registerBase + destination] = (a.x - b.x) /
                    (abs(c.x) > 1e-6 ? c.x : 1e-6); break;
            case NFL_REG_OP_BASIS_VALUE:
            case NFL_REG_OP_BASIS_GRADIENT:
            case NFL_REG_OP_BASIS_GRADVAL:
            case NFL_REG_OP_BASIS_SIMPLEX:
            case NFL_REG_OP_BASIS_CELLULAR:
            {
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u);
                uint basis = opcode == NFL_REG_OP_BASIS_VALUE ? NOISE_FLOW_BASIS_VALUE :
                    opcode == NFL_REG_OP_BASIS_GRADIENT ? NOISE_FLOW_BASIS_GRADIENT :
                    opcode == NFL_REG_OP_BASIS_GRADVAL ? NOISE_FLOW_BASIS_GRADVAL :
                    opcode == NFL_REG_OP_BASIS_CELLULAR ? NOISE_FLOW_BASIS_CELLULAR : NOISE_FLOW_BASIS_SIMPLEX;
                uint cellularMode = opcode == NFL_REG_OP_BASIS_CELLULAR ? (uint)parameters.y : 0u;
                uint distanceFunction = opcode == NFL_REG_OP_BASIS_CELLULAR ? (uint)parameters.z : NOISE_FLOW_CELL_EUCLIDEAN;
                uint interpolation = opcode == NFL_REG_OP_BASIS_CELLULAR ? 0u : (uint)parameters.x;
                scaledPosition = NFLScaleDomain3D(a.xyz, c.x);
                _RegisterValues[registerBase + destination] = dimension == 2u
                    ? NoiseFlowSampleBasis2D(scaledPosition.xy, basis, NFLRegisterSeed(b.x), interpolation, cellularMode, distanceFunction)
                    : NoiseFlowSampleBasis3D(scaledPosition, basis, NFLRegisterSeed(b.x), interpolation, cellularMode, distanceFunction);
                break;
            }
            case NFL_REG_OP_NOISE_3D:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u);
                scaledPosition = a.xyz * b.x;
                _RegisterValues[registerBase + destination] = dimension == 2u
                    ? NFLBasisFbm2D(scaledPosition.xy, NFLRegisterSeed(c.x), NOISE_FLOW_BASIS_SIMPLEX, NOISE_FLOW_INTERP_QUINTIC, 1u, 1.0, 2.0, 0.5)
                    : NFLBasisFbm3D(scaledPosition, NFLRegisterSeed(c.x), NOISE_FLOW_BASIS_SIMPLEX, NOISE_FLOW_INTERP_QUINTIC, 1u, 1.0, 2.0, 0.5);
                break;
            case NFL_REG_OP_FRACTAL:
            {
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u);
                d = NFL_REG_READ(3u); e = NFL_REG_READ(4u); float4 scale = NFL_REG_READ(5u);
                float lacunarity = d.x;
                uint octaveCount = min((uint)max(0.0, round(c.x)), 64u);
                uint seed = NFLRegisterSeed(b.x);
                NFLFractalAccumulator fractal = NFLFractalBegin((uint)parameters.x,
                    lacunarity, e.x);
                float3 octavePosition = NFLScaleDomain3D(a.xyz, scale.x);
                [loop] for (uint octave = 0u; octave < octaveCount; octave++)
                {
                    float octaveSample = dimension == 2u
                        ? NoiseFlowSampleBasis2D(octavePosition.xy, (uint)parameters.y,
                            seed + octave * 300u, (uint)parameters.z, 0u, NOISE_FLOW_CELL_EUCLIDEAN)
                        : NoiseFlowSampleBasis3D(octavePosition, (uint)parameters.y,
                            seed + octave * 300u, (uint)parameters.z, 0u, NOISE_FLOW_CELL_EUCLIDEAN);
                    NFLFractalAccumulate(fractal, octaveSample);
                    octavePosition *= lacunarity;
                }
                _RegisterValues[registerBase + destination] = NFLFractalFinishRaw(fractal);
                break;
            }
            case NFL_REG_OP_RANDOMIZE: a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); _RegisterValues[registerBase + destination] = a.x * NoiseFlowHashToSignedFloat(NoiseFlowHash(NFLRegisterSeed(b.x))); break;
            case NFL_REG_OP_STEP: a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); _RegisterValues[registerBase + destination] = NFLStep(a.x, b.x); break;
            case NFL_REG_OP_LINEAR_STEP:
            case NFL_REG_OP_SMOOTH_STEP:
            case NFL_REG_OP_SMOOTHER_STEP:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u);
                _RegisterValues[registerBase + destination] = opcode == NFL_REG_OP_LINEAR_STEP
                    ? NFLLinearStep(b.x, c.x, a.x)
                    : opcode == NFL_REG_OP_SMOOTH_STEP ? NFLSmoothStep(b.x, c.x, a.x) : NFLSmootherStep(b.x, c.x, a.x); break;
            case NFL_REG_OP_CURVE_SECTION:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u); d = NFL_REG_READ(3u); e = NFL_REG_READ(4u);
                _RegisterValues[registerBase + destination] = NFLCurveSection(d.x, b.x, c.x, d.x, e.x, a.x); break;
            case NFL_REG_OP_HEX_TILE: a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); _RegisterValues[registerBase + destination] = NFLHexTile(a.xy, NFLRegisterSeed(b.x)); break;
            case NFL_REG_OP_HEX_BUMP: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = NFLHexBump(a.xy); break;
            case NFL_REG_OP_SEEDER:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = asint(asuint((int)round(a.x)) +
                    asuint((int)round(b.x))); break;
            case NFL_REG_OP_COMBINE_RGBA: a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u); d = NFL_REG_READ(3u); _RegisterValues[registerBase + destination] = NFLColor(a.x, b.x, c.x, d.x); break;
            case NFL_REG_OP_EXTRACT_RED: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = NFLExtractRed(a); break;
            case NFL_REG_OP_EXTRACT_GREEN: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = NFLExtractGreen(a); break;
            case NFL_REG_OP_EXTRACT_BLUE: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = NFLExtractBlue(a); break;
            case NFL_REG_OP_EXTRACT_ALPHA: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = NFLExtractAlpha(a); break;
            case NFL_REG_OP_GRAYSCALE: a = NFL_REG_READ(0u); _RegisterValues[registerBase + destination] = NFLGrayscale(a.x); break;
            case NFL_REG_OP_COMBINE_HSVA: a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u); d = NFL_REG_READ(3u); _RegisterValues[registerBase + destination] = NFLCombineHSVA(a.x, b.x, c.x, d.x); break;
            case NFL_REG_OP_SCALE_DOMAIN_POSITION:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = float4(NFLScaleDomain3D(a.xyz, b.x), 0.0); break;
            case NFL_REG_OP_SCALE_X_POSITION:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = float4(NFLScaleX3D(a.xyz, b.x), 0.0); break;
            case NFL_REG_OP_SCALE_Y_POSITION:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = float4(NFLScaleY3D(a.xyz, b.x), 0.0); break;
            case NFL_REG_OP_SCALE_Z_POSITION:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = float4(NFLScaleZ3D(a.xyz, b.x), 0.0); break;
            case NFL_REG_OP_TRANSLATE_DOMAIN_POSITION:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = float4(NFLTranslateDomain3D(a.xyz, b.x), 0.0); break;
            case NFL_REG_OP_TRANSLATE_X_POSITION:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = float4(NFLTranslateX3D(a.xyz, b.x), 0.0); break;
            case NFL_REG_OP_TRANSLATE_Y_POSITION:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = float4(NFLTranslateY3D(a.xyz, b.x), 0.0); break;
            case NFL_REG_OP_TRANSLATE_Z_POSITION:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u);
                _RegisterValues[registerBase + destination] = float4(NFLTranslateZ3D(a.xyz, b.x), 0.0); break;
            case NFL_REG_OP_ROTATE_DOMAIN_POSITION:
                a = NFL_REG_READ(0u); b = NFL_REG_READ(1u); c = NFL_REG_READ(2u);
                _RegisterValues[registerBase + destination] = dimension == 2u
                    ? float4(NFLRotateDomain2D(a.xy, b.x), 0.0, 0.0)
                    : float4(NFLRotateDomain3D(a.xyz, b.x, c.xyz), 0.0); break;
            default:
                _RegisterValues[registerBase + destination] = float4(0.5, 0.0, 0.5, 1.0); break;
        }
    }

    return _RegisterValues[registerBase + outputRegister];
}

#undef NFL_REG_READ
