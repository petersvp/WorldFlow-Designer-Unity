#ifndef NFL_MATH_INCLUDED
#define NFL_MATH_INCLUDED

float NFLAdd(float a, float b) { return a + b; }
float4 NFLAdd(float4 a, float4 b) { return a + b; }
float NFLSubtract(float a, float b) { return a - b; }
float4 NFLSubtract(float4 a, float4 b) { return a - b; }
float NFLMultiply(float a, float b) { return a * b; }
float4 NFLMultiply(float4 a, float4 b) { return a * b; }
float NFLDivide(float a, float b) { return a / b; }
float4 NFLDivide(float4 a, float4 b) { return a / b; }
float NFLMin(float a, float b) { return min(a, b); }
float4 NFLMin(float4 a, float4 b) { return min(a, b); }
float NFLMax(float a, float b) { return max(a, b); }
float4 NFLMax(float4 a, float4 b) { return max(a, b); }
float NFLAbs(float value) { return abs(value); }
float4 NFLAbs(float4 value) { return abs(value); }
float NFLPow(float value, float exponent) { return pow(value, exponent); }
float4 NFLPow(float4 value, float4 exponent) { return pow(value, exponent); }
float NFLSin(float value) { return sin(value); }
float4 NFLSin(float4 value) { return sin(value); }
float NFLCos(float value) { return cos(value); }
float4 NFLCos(float4 value) { return cos(value); }
float NFLTan(float value) { return tan(value); }
float4 NFLTan(float4 value) { return tan(value); }
float NFLASin(float value) { return asin(value); }
float4 NFLASin(float4 value) { return asin(value); }
float NFLACos(float value) { return acos(value); }
float4 NFLACos(float4 value) { return acos(value); }
float NFLATan(float value) { return atan(value); }
float4 NFLATan(float4 value) { return atan(value); }
float NFLScaleOffset(float value, float scale, float offset) { return value * scale + offset; }
float4 NFLScaleOffset(float4 value, float scale, float offset) { return value * scale + offset; }

#endif
