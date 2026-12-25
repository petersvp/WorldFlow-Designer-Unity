float EdgeFraction(float firstDensity, float secondDensity)
{
    const float epsilon = 1e-10;
    float denominator = secondDensity - firstDensity;
    float safeDenominator = abs(denominator) > epsilon ? denominator : epsilon;
    // A marching-cubes edge normally straddles zero; keep a defined midpoint for degenerate input.
    return abs(denominator) > epsilon
        ? saturate(-firstDensity / safeDenominator) : 0.5;
}
