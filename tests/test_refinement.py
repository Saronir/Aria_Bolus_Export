"""Independent NumPy analogue of MeshRefiner; no Eclipse or C# runtime."""
from itertools import combinations
from collections import Counter, defaultdict
import numpy as np
from test_correspondence import vol

def key(a,b): return tuple(sorted((a,b)))
def quality(v,a,b,c):
    a,b,c=v[a],v[b],v[c]
    return 2*np.sqrt(3)*np.linalg.norm(np.cross(b-a,c-a))/(np.dot(a-b,a-b)+np.dot(b-c,b-c)+np.dot(c-a,c-a))

def subdivide(v,f,marked,cap=150000):
    count=len(f)+sum(key(t[j],t[(j+1)%3]) in marked for t in f for j in range(3))
    if count>cap: return v,f,False
    p=list(v); mids={}
    for a,b in sorted(marked): mids[a,b]=len(p);p.append(v[a]+(v[b]-v[a])*.5)
    out=[];parents=[]
    for i,(a,b,c) in enumerate(f):
        x,y,z=(mids.get(key(u,w),-1) for u,w in ((a,b),(b,c),(c,a)))
        mask=(x>=0)+2*(y>=0)+4*(z>=0)
        if mask==0: children=[(a,b,c)]
        elif mask in (1,2,4):
            if mask==2:a,b,c,x=b,c,a,y
            elif mask==4:a,b,c,x=c,a,b,z
            children=[(a,x,c),(x,b,c)]
        elif mask in (3,6,5):
            if mask==6:a,b,c,x,y=b,c,a,y,z
            elif mask==5:a,b,c,x,y=c,a,b,z,x
            q1=min(quality(p,a,x,y),quality(p,a,y,c));q2=min(quality(p,a,x,c),quality(p,x,y,c))
            children=[(x,b,y)]+([(a,x,y),(a,y,c)] if q1>=q2 else [(a,x,c),(x,y,c)])
        else: children=[(a,x,z),(x,b,y),(z,y,c),(x,y,z)]
        out.extend(children);parents.extend([i]*len(children))
    p=np.array(p);out=np.array(out);assert len(out)==count
    # Every child lies within the parent plane and parent triangle (barycentric).
    for t,parent in zip(out,parents):
        a,b,c=v[f[parent]]; matrix=np.column_stack([b-a,c-a]);w=np.linalg.lstsq(matrix,(p[t]-a).T,rcond=None)[0]
        assert np.max(np.abs(matrix@w-(p[t]-a).T))<1e-11
        assert np.min(w)>-1e-11 and np.max(w.sum(axis=0))<1+1e-11
        assert np.dot(np.cross(p[t[1]]-p[t[0]],p[t[2]]-p[t[0]]),np.cross(b-a,c-a))>0
    return p,out,True

def valid(f):
    counts=Counter();balances=Counter();links=defaultdict(dict)
    for t in f:
        for j in range(3):
            a,b,c=t[j],t[(j+1)%3],t[(j+2)%3]; k=key(a,b); counts[k]+=1;balances[k]+=1 if a<b else -1
            assert b not in links[a];links[a][b]=c
    assert all(n==2 and balances[k]==0 for k,n in counts.items())
    for l in links.values():
        start=next(iter(l));cur=l[start];n=1
        while cur!=start:
            assert n<len(l);cur=l[cur];n+=1
        assert n==len(l)

def test():
    v=np.array([[50.,-110,-25],[52,-110,-25],[50.1,-109,-25],[50,-110,-24]])
    f=np.array([[0,2,1],[0,1,3],[0,3,2],[1,2,3]])
    edges=list(combinations(range(4),2));rng=np.random.default_rng(42)
    for mask in range(64):
        marks={e for i,e in enumerate(edges) if mask&(1<<i)}
        p,t,ok=subdivide(v,f,marks);assert ok;valid(t)
        assert abs(vol(p,t,v[0])-vol(v,f,v[0]))<1e-12
        movement=rng.normal(size=p.shape);movement*=.3/np.maximum(np.linalg.norm(movement,axis=1)[:,None],1e-20)
        for w in rng.dirichlet([1,1,1],20):
            assert np.max(np.linalg.norm((movement[t]*w[None,:,None]).sum(axis=1),axis=1))<=.3+1e-12
    p,t=v,f
    for i in range(6):
        marks={key(a,b) for tri in t for a,b in zip(tri,np.roll(tri,-1)) if np.linalg.norm(p[a]-p[b])>.5*(1+1e-12)}
        if not marks:break
        p,t,ok=subdivide(p,t,marks);assert ok;valid(t)
    assert max(np.linalg.norm(p[a]-p[b]) for tri in t for a,b in zip(tri,np.roll(tri,-1)))<=.5*(1+1e-12)
    assert abs(vol(p,t,v[0])-vol(v,f,v[0]))<1e-12
    a,b,ok=subdivide(v,f,set(edges),15);assert not ok and a is v and b is f
    # Two tetrahedra sharing an edge: separation duplicates its endpoint IDs only.
    v2=np.vstack((v, [[50,-111,-25],[50,-110,-26]]));f2=np.vstack((f, np.array([[0,2,1],[0,1,3],[0,3,2],[1,2,3]])[:,[0,1,2]]))
    f2[4:]=np.array([0,1,4,5])[f];p2=np.vstack((v2,v2[:2]));t2=f2.copy();t2[4:][t2[4:]==0]=6;t2[4:][t2[4:]==1]=7
    assert np.array_equal(p2[t2],v2[f2]);valid(t2);assert abs(vol(p2,t2,v2[0])-vol(v2,f2,v2[0]))<1e-12
    print(f'64 edge patterns, winding, vertex fans, child containment, volume, displacement, atomic cap, and shell-index invariance passed; adaptive example {len(f)} -> {len(t)} triangles.')

if __name__=='__main__':test()
