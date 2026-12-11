"""Independent NumPy analogue; tests numerical formulas, not the ESAPI runtime."""
import numpy as np

def vol(p,f,o):
    a,b,c=(p[f[:,i]]-o for i in range(3));return np.sum(a*np.cross(b,c))/6

def gradient(p,f,o):
    a,b,c=(p[f[:,i]]-o for i in range(3));g=np.zeros_like(p);w=np.zeros(len(p));area=np.linalg.norm(np.cross(b-a,c-a),axis=1)/6
    for k,v in enumerate([np.cross(b,c),np.cross(c,a),np.cross(a,b)]):
        np.add.at(g,f[:,k],v/6);np.add.at(w,f[:,k],area)
    return g,w

def safe(o,p,f):
    n=lambda v:np.cross(v[f[:,1]]-v[f[:,0]],v[f[:,2]]-v[f[:,0]])
    a,b=n(o),n(p);s=(b*b).sum(1);return np.all((s>1e-24)&(s>=.01*(a*a).sum(1))&((a*b).sum(1)>0))

def clamp(o,p,r):
    d=p-o;l=np.linalg.norm(d,axis=1);return o+d*np.minimum(1,r/np.maximum(l,1e-30))[:,None]

def solve(o,p,f,iterations=12,r=.29999999,step=.05,tol=.001):
    target=vol(o,f,o[0]);desired=p.copy();steps=0
    def accept(x):return abs(vol(x,f,o[0])-target)/abs(target)<=tol and np.max(np.linalg.norm(x-o,axis=1))<=r+1e-10 and safe(o,x,f)
    if safe(o,p,f):
        for k in range(iterations):
            if accept(p):return p,steps,1
            g,w=gradient(p,f,o[0]);length=np.linalg.norm(g,axis=1);direction=g/length[:,None];b=np.sum((p-o)*direction,axis=1);c=np.sum((p-o)**2,axis=1)-r*r
            root=np.sqrt(np.maximum(0,b*b-c));lo=np.maximum(-step,np.minimum(0,-b-root));hi=np.minimum(step,np.maximum(0,-b+root));slope=length/w
            needed=target-vol(p,f,o[0]);goal=np.clip(needed,length@lo,length@hi)
            if abs(goal)<=1e-12:break
            left=min(0,np.min(lo/slope));right=max(0,np.max(hi/slope))
            for _ in range(36):
                mid=(left+right)/2
                if length@np.clip(mid*slope,lo,hi)<goal:left=mid
                else:right=mid
            movement=np.clip((left+right)/2*slope,lo,hi)
            for j in range(12):
                trial=clamp(o,p+direction*movement[:,None]*2**-j,r)
                if safe(o,trial,f) and np.sign(vol(trial,f,o[0]))==np.sign(target) and abs(vol(trial,f,o[0])-target)<abs(needed):p=trial;steps+=1;break
            else:break
        if accept(p):return p,steps,1
    for j in range(1,17):
        beta=2**-j;p=o+beta*(desired-o)
        if accept(p):return p,steps,beta
    raise RuntimeError('no feasible blend')

def test():
    o=np.array([[0.,0,0],[1,0,0],[0,1,0],[0,0,1]])+np.array([50,-110,-25]);f=np.array([[0,2,1],[0,1,3],[0,3,2],[1,2,3]])
    rng=np.random.default_rng(42)
    for reversed_winding in (False,True):
        faces=f[:,::-1] if reversed_winding else f
        g,w=gradient(o,faces,o[0]);target=vol(o,faces,o[0]);assert np.isclose(abs(target),1/6)
        for i in range(4):
            for j in range(3):
                d=np.zeros_like(o);d[i,j]=1e-5;fd=(vol(o+d,faces,o[0])-vol(o-d,faces,o[0]))/2e-5;assert abs(fd-g[i,j])<2e-9
        for factor in (.9,1.1):
            desired=o.mean(0)+(o-o.mean(0))*factor
            for iterations in (12,0):
                p,steps,beta=solve(o,desired,faces,iterations)
                error=abs(vol(p,faces,o[0])-target)/abs(target);bound=np.max(np.linalg.norm(p-o,axis=1));assert error<=.001 and bound<=.3 and safe(o,p,faces)
                weights=rng.dirichlet([1,1,1],1000)
                for face in faces:assert np.max(np.linalg.norm(weights@(p[face]-o[face]),axis=1))<=bound+1e-12
                assert (beta==1)==(iterations==12)
                print(f'winding={reversed_winding}, scale={factor}, iterations={iterations}: steps={steps}, blend={beta:g}, error={error*100:.6f}%, bound={bound:.6f} mm')
    # Trilinear interpolation: exact affine field and gradient, physical spacing.
    a,b,c,d,e,f,g,j=1,3,-2,0,5,7,2,4;u,v,w=.2,.4,.6;h=.5
    L=lambda a,b,t:a+(b-a)*t
    value=L(L(L(a,b,u),L(c,d,u),v),L(L(e,f,u),L(g,j,u),v),w)
    grad=np.array([L(L(b-a,d-c,v),L(f-e,j-g,v),w),L(L(c-a,d-b,u),L(g-e,j-f,u),w),L(L(e-a,f-b,u),L(g-c,j-d,u),v)])/h
    assert abs(value-2.6)<1e-12 and np.allclose(grad,[4,-6,8]);print('Affine field and physical gradient passed; barycentric bound passed.')
if __name__=='__main__':test()
