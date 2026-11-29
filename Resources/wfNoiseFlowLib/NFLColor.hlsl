#ifndef NFL_COLOR_INCLUDED
#define NFL_COLOR_INCLUDED

float4 NFLColor(float red, float green, float blue, float alpha)
{
    return float4(red, green, blue, alpha);
}

float NFLExtractRed(float4 color) { return color.r; }
float NFLExtractGreen(float4 color) { return color.g; }
float NFLExtractBlue(float4 color) { return color.b; }
float NFLExtractAlpha(float4 color) { return color.a; }
float4 NFLGrayscale(float value) { return float4(value, value, value, 1.0); }
float4 NFLCombineRGBA(float red, float green, float blue, float alpha)
{
    return float4(red, green, blue, alpha);
}

float3 NFLHSVToRGB(float3 hsv)
{
    float hue = frac(hsv.x / 360.0) * 6.0;
    float chroma = hsv.z * hsv.y;
    float x = chroma * (1.0 - abs(fmod(hue, 2.0) - 1.0));
    float3 rgb;
    [branch] if (hue < 1.0) rgb = float3(chroma, x, 0.0);
    else [branch] if (hue < 2.0) rgb = float3(x, chroma, 0.0);
    else [branch] if (hue < 3.0) rgb = float3(0.0, chroma, x);
    else [branch] if (hue < 4.0) rgb = float3(0.0, x, chroma);
    else [branch] if (hue < 5.0) rgb = float3(x, 0.0, chroma);
    else rgb = float3(chroma, 0.0, x);
    return rgb + (hsv.z - chroma);
}

float4 NFLCombineHSVA(float hue, float saturation, float value, float alpha)
{
    return float4(NFLHSVToRGB(float3(hue, saturation, value)), alpha);
}

float3 NFLRGBToHSV(float3 rgb)
{
    float maximum = max(rgb.r, max(rgb.g, rgb.b));
    float minimum = min(rgb.r, min(rgb.g, rgb.b));
    float delta = maximum - minimum;
    float hue = 0.0;
    [branch] if (delta > 0.0)
    {
        [branch] if (maximum == rgb.r) hue = 60.0 * fmod((rgb.g - rgb.b) / delta, 6.0);
        else [branch] if (maximum == rgb.g) hue = 60.0 * ((rgb.b - rgb.r) / delta + 2.0);
        else hue = 60.0 * ((rgb.r - rgb.g) / delta + 4.0);
        [branch] if (hue < 0.0) hue += 360.0;
    }
    float saturation = maximum > 0.0 ? delta / maximum : 0.0;
    return float3(hue, saturation, maximum);
}

float4 NFLRGBAToHSVA(float4 color)
{
    return float4(NFLRGBToHSV(color.rgb), color.a);
}

#endif
