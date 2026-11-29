Shader "Hidden/WorldFlow/NoisePreviewSlice"
{
    Properties
    {
        _MainTex ("Volume", 3D) = "black" {}
        _Slice ("Slice", Float) = 0.5
    }

    SubShader
    {
        ZTest Always
        ZWrite Off
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler3D _MainTex;
            float _Slice;

            fixed4 frag(v2f_img input) : SV_Target
            {
                return tex3D(_MainTex, float3(input.uv, _Slice));
            }
            ENDCG
        }
    }
}
