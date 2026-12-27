Shader "WorldFlow/Uniform Grid"
{
    Properties
    {
        _BaseColor("Color", Color) = (0.46, 0.62, 0.32, 1)
        _BaseMap("Surface", 2D) = "white" {}
        [ToggleUI] _ShowBiomes("Preview Biome Weights", Float) = 0
        [HideInInspector] _WfTextureArray0("Albedo", 2DArray) = "" {}
        [HideInInspector] _WfTextureArray1("Normals", 2DArray) = "" {}
        [HideInInspector] _WfResident("Resident support", Float) = 1
        [HideInInspector] _WfClipMask("Hull clipping support", Float) = 1
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "WorldFlowHeightDisplacement"="VertexHeightNormal" }
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local _ WF_RESIDENT
            #pragma multi_compile_local _ WF_INDIRECT
            #pragma multi_compile_local _ WF_CLIPPING
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _BaseMap_ST;
                float _ShowBiomes;
            CBUFFER_END
            Texture2D<float4> _WfHeightNormal;
            uint _WfHeightWidth;
            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            TEXTURE2D_ARRAY(_WfTextureArray0);
            TEXTURE2D_ARRAY(_WfTextureArray1);
            SAMPLER(sampler_WfTextureArray0);
            SAMPLER(sampler_WfTextureArray1);
            uint _WfMode, _WfSlot, _WfAlbedo, _WfNormals, _WfVolume;
            static const uint MaterialSlots = 1, FixedChannels = 2, Indexed = 3;
            static const uint PaletteSize = 16;
            #ifdef WF_RESIDENT
                #ifdef WF_INDIRECT
                    #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawArgs
                    #include "UnityIndirect.cginc"
                #endif
                struct GridVertex { float4 position, normal, tangent, uv, weights, ids; };
                StructuredBuffer<GridVertex> _WfVertices;
                StructuredBuffer<uint> _WfIndices;
                float4x4 _WfToWorld, _WfNormalMatrix;
                uint _WfChannels, _WfPageVertices;
                float _WfOriginY;
                float3 _WfHeightLimits;
                #ifdef WF_CLIPPING
                    #include "TerrainClipMask.hlsl"
                #endif
            #endif

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
                float3 positionWS : TEXCOORD2;
                float4 palette0 : TEXCOORD4;
                float4 palette1 : TEXCOORD5;
                float4 palette2 : TEXCOORD6;
                float4 palette3 : TEXCOORD7;
                float4 tangentWS : TEXCOORD8;
                float3 terrainPosition : TEXCOORD3;
                float3 terrainNormal : TEXCOORD9;
                half3 tint : COLOR0;
            };

            #ifdef WF_RESIDENT
            Varyings Vert(uint id : SV_VertexID)
            #else
            Varyings Vert(float3 position : POSITION, float3 normal : NORMAL, float4 tangent : TANGENT,
                float2 uv : TEXCOORD0, float4 weights : TEXCOORD1, float4 ids : TEXCOORD2, half4 tint : COLOR, uint id : SV_VertexID)
            #endif
            {
                Varyings output;
                #ifdef WF_RESIDENT
                    #ifdef WF_INDIRECT
                        InitIndirectDrawArgs(0);
                        id = GetIndirectVertexID(id);
                    #endif
                    // Heightfields use a conventional index per vertex (page size 1).
                    uint physical = _WfIndices[id/_WfPageVertices] + id%_WfPageVertices;
                    GridVertex v = _WfVertices[physical];
                    output.tint = float3(v.uv.zw,v.normal.w);
                    output.terrainPosition = float3(v.uv.x, v.position.y + _WfOriginY, v.uv.y);
                    output.terrainNormal = v.normal.xyz;
                    output.positionWS = mul(_WfToWorld, v.position).xyz;
                    output.normalWS = (_WfChannels & 1u) ? mul((float3x3)_WfNormalMatrix, v.normal.xyz) : 0;
                    float2 uv = (_WfChannels & 8u) ? v.uv.xy : 0;
                    float4 weights = v.weights, ids = v.ids;
                    output.tangentWS = float4(mul((float3x3)_WfToWorld,v.tangent.xyz),
                        v.tangent.w * sign(determinant((float3x3)_WfToWorld)));
                #else
                    [branch] if (_WfHeightWidth != 0)
                    {
                        float4 sampleData = _WfHeightNormal.Load(int3(id%_WfHeightWidth,id/_WfHeightWidth,0));
                        position.y = sampleData.w;
                        normal = sampleData.xyz;
                        tangent = float4(normalize(float3(normal.y,-normal.x,0)),-1);
                    }
                    output.positionWS = TransformObjectToWorld(position);
                    output.tint = tint.rgb;
                    output.terrainPosition = position;
                    output.terrainNormal = normal;
                    output.normalWS = TransformObjectToWorldNormal(normal, false);
                    output.tangentWS = float4(TransformObjectToWorldDir(tangent.xyz,false), tangent.w * GetOddNegativeScale());
                #endif
                // Expand sparse IDs before interpolation: neighboring vertices need not
                // have the same four influences, or store them in the same order.
                output.palette0 = _WfMode == FixedChannels ? weights : float4(1,0,0,0);
                output.palette1 = output.palette2 = output.palette3 = 0;
                if (_WfMode == Indexed)
                {
                    output.palette0 = 0;
                    [unroll] for (uint j=0; j<4; ++j)
                    {
                        uint key = (uint)ids[j];
                        uint channel = key & 3;
                        float4 contribution = weights[j] * float4(channel == 0, channel == 1, channel == 2, channel == 3);
                        if (key < 4) output.palette0 += contribution;
                        else if (key < 8) output.palette1 += contribution;
                        else if (key < 12) output.palette2 += contribution;
                        else output.palette3 += contribution;
                    }
                }
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.uv = TRANSFORM_TEX(uv, _BaseMap);
                return output;
            }

            float3 PreviewColor(uint id)
            {
                if (id == 0) return float3(1,0,0);
                if (id == 1) return float3(0,1,0);
                if (id == 2) return float3(0,0,1);
                const float hueStep = 0.61803399;
                return saturate(abs(frac(id*hueStep + float3(0, 2.0/3.0, 1.0/3.0))*6-3)-1);
            }

            float3 SurfaceColor(Varyings input, float2 uv, float2 dx, float2 dy, out float3 normalTS)
            {
                float3 albedo = 0;
                normalTS = 0;
                uint count = _WfMode == Indexed ? PaletteSize : (_WfMode == FixedChannels ? 4 : 1);
                [loop] for (uint i=0; i<count; ++i)
                {
                    uint j = i & 3;
                    float w = i < 4 ? input.palette0[j] : i < 8 ? input.palette1[j] :
                        i < 12 ? input.palette2[j] : input.palette3[j];
                    [branch] if (w <= 0) continue;
                    if (_ShowBiomes > 0)
                        albedo += w * PreviewColor(_WfMode == MaterialSlots ? _WfSlot : i);
                    else
                    {
                        float3 coord = float3(uv, i);
                        if (_WfAlbedo != 0)
                            albedo += w * _WfTextureArray0.SampleGrad(sampler_WfTextureArray0, coord, dx, dy).rgb;
                        else albedo += w;
                        if (_WfNormals != 0)
                            normalTS += w * (_WfTextureArray1.SampleGrad(sampler_WfTextureArray1, coord, dx, dy).rgb*2-1);
                    }
                }
                if (_ShowBiomes > 0) return albedo;
                return albedo * _BaseMap.SampleGrad(sampler_BaseMap,uv,dx,dy).rgb * _BaseColor.rgb;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 px = ddx(input.positionWS), py = ddy(input.positionWS);
                float3 dx = ddx(input.terrainPosition), dy = ddy(input.terrainPosition);
                float2 ux = ddx(input.uv), uy = ddy(input.uv);
                #ifdef WF_RESIDENT
                    if (_WfHeightLimits.z != 0)
                        clip(float2(input.terrainPosition.y-_WfHeightLimits.x,_WfHeightLimits.y-input.terrainPosition.y));
                #endif
                #if defined(WF_RESIDENT) && defined(WF_CLIPPING)
                    if (WfInsideHullUnion(input.terrainPosition) != (_WfInclusive != 0)) discard;
                #endif
                float3 n = normalize(dot(input.normalWS,input.normalWS)>0 ? input.normalWS : cross(py,px));
                float3 color = 0, normalTS;
                if (_WfVolume != 0)
                {
                    // Object-space triplanar projections keep caves and overhangs textured.
                    float3 w = abs(dot(input.terrainNormal,input.terrainNormal)>0 ?
                        input.terrainNormal : normalize(cross(dy,dx)));
                    w *= w;
                    w /= dot(w,float3(1,1,1));
                    float3 mapped = 0;
                    [unroll] for (int axis=0; axis<3; ++axis)
                    {
                        if (w[axis] <= 0) continue;
                        int u = axis == 0 ? 2 : 0, v = axis == 1 ? 2 : 1;
                        float2 uv = float2(input.terrainPosition[u],input.terrainPosition[v]);
                        float2 sx = float2(dx[u],dx[v])*_BaseMap_ST.xy;
                        float2 sy = float2(dy[u],dy[v])*_BaseMap_ST.xy;
                        color += w[axis]*SurfaceColor(input,TRANSFORM_TEX(uv,_BaseMap),sx,sy,normalTS);
                        float3 t = px*sy.y-py*sx.y, b = py*sx.x-px*sy.x;
                        float orientation = sign(sx.x*sy.y-sx.y*sy.x);
                        if (_WfNormals != 0 && orientation != 0)
                            mapped += w[axis]*(n*normalTS.z + orientation*(normalize(t)*normalTS.x + normalize(b)*normalTS.y));
                    }
                    if (dot(mapped,mapped)>0) n = normalize(mapped);
                }
                else
                {
                    color = SurfaceColor(input,input.uv,ux,uy,normalTS);
                    if (_WfNormals != 0 && abs(input.tangentWS.w)>0 && dot(normalTS,normalTS)>0)
                    {
                        float3 t = normalize(input.tangentWS.xyz - n * dot(input.tangentWS.xyz,n));
                        float3 b = cross(n,t) * input.tangentWS.w;
                        n = normalize(t * normalTS.x + b * normalTS.y + n * normalTS.z);
                    }
                }
                if (_ShowBiomes > 0) return half4(color,1);
                Light sun = GetMainLight();
                half3 lighting = SampleSH(n) + sun.color * saturate(dot(n, sun.direction));
                return half4(color * input.tint * lighting, 1);
            }
            ENDHLSL
        }
    }
}
