// Six float4s, matching TerrainMesher.VertexStride. Each QEF is in lattice units
// relative to its node's lower corner: x^T A x - 2 b^T x + c.
struct DcNode
{
    float4 diagonal;  // A diagonal, total weight
    float4 crossTerm; // xy, xz, yz, c
    float4 rhs;       // b
    float4 mass;      // sum of weighted intersection positions
    float4 normal;    // sum of weighted outward normals
    float4 solution;  // local representative and accepted side length
};

float3x3 QefMatrix(DcNode q)
{
    float3 d = q.diagonal.xyz, e = q.crossTerm.xyz;
    return float3x3(d.x,e.x,e.y, e.x,d.y,e.z, e.y,e.z,d.z);
}

void AddPlane(inout DcNode q, float3 p, float3 n, float weight)
{
    float distance = dot(n,p);
    q.diagonal += weight*float4(n*n,1);
    q.crossTerm += weight*float4(n.x*n.y, n.x*n.z, n.y*n.z, distance*distance);
    q.rhs.xyz += weight*n*distance;
    q.mass.xyz += weight*p;
    q.normal.xyz += weight*n;
}

void AddChild(inout DcNode parent, DcNode child, float3 offset)
{
    // Translate the child's plane distances by n.offset before accumulating.
    float3 shift = mul(QefMatrix(child),offset);
    parent.diagonal += child.diagonal;
    parent.crossTerm += child.crossTerm;
    parent.crossTerm.w += dot(offset,2*child.rhs.xyz+shift);
    parent.rhs.xyz += child.rhs.xyz+shift;
    parent.mass.xyz += child.mass.xyz+offset*child.diagonal.w;
    parent.normal.xyz += child.normal.xyz;
}

void JacobiPair(inout float3x3 a, inout float3x3 basis, int i, int j)
{
    const float relativeEpsilon = 1e-7;
    float off = a[i][j];
    if (abs(off) <= relativeEpsilon*(abs(a[i][i])+abs(a[j][j]))) return;
    float tau = (a[j][j]-a[i][i])/(2*off);
    float t = (tau < 0 ? -1.0 : 1.0)/(abs(tau)+sqrt(1+tau*tau));
    float c = rsqrt(1+t*t), s = c*t;
    float3x3 rotation = float3x3(1,0,0,0,1,0,0,0,1);
    rotation[i][i] = c;
    rotation[j][j] = c;
    rotation[i][j] = s;
    rotation[j][i] = -s;
    a = mul(transpose(rotation),mul(a,rotation));
    basis = mul(basis,rotation);
}

// Rank-aware pseudoinverse around the mass point. In particular, a plane
// preserves both unconstrained coordinates and a crease preserves one.
float SolveQef(inout DcNode q)
{
    const int sweeps = 5;
    const float relativeRank = 1e-4;
    float3 mass = q.mass.xyz/q.diagonal.w;
    float3x3 coefficients = QefMatrix(q);
    float3x3 a = coefficients, basis = float3x3(1,0,0,0,1,0,0,0,1);
    [loop] for (int k=0; k<sweeps; ++k)
    {
        JacobiPair(a,basis,0,1);
        JacobiPair(a,basis,0,2);
        JacobiPair(a,basis,1,2);
    }
    float3 lambda = float3(a[0][0],a[1][1],a[2][2]);
    float threshold = max(lambda.x,max(lambda.y,lambda.z))*relativeRank;
    float3 projected = mul(transpose(basis),q.rhs.xyz-mul(coefficients,mass));
    [unroll] for (int i=0; i<3; ++i)
        projected[i] = lambda[i] > threshold ? projected[i]/lambda[i] : 0;
    float3 x = mass + mul(basis,projected);
    if (!all(isfinite(x)) || any(x < 0) || any(x > q.solution.w))
        x = clamp(mass,0,q.solution.w);
    q.solution.xyz = x;
    return max(0,dot(x,mul(coefficients,x)-2*q.rhs.xyz)+q.crossTerm.w)/q.diagonal.w;
}
