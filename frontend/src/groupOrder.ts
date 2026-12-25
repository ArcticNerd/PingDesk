import type {Group} from './model'

// The server supports top-level groups and one level of subgroups.
export function groupTree(groups:Group[]){
  const branches=new Map<number,Group[]>()
  for(const group of groups){
    const parent=group.parent||0
    if(!branches.has(parent))branches.set(parent,[])
    branches.get(parent)!.push(group)
  }
  return (branches.get(0)??[]).flatMap(root=>[root,...(branches.get(root.id)??[])])
}

// Reorder only sibling slots. Never sort a device's group IDs (policy priority).
export function reorderGroups(groups:Group[],id:number,target:number){
  const source=groups.find(g=>g.id===id)
  if(!source||id===target)return groups
  const sameParent=(g:Group)=>(g.parent||0)===(source.parent||0)
  const siblings=groups.filter(sameParent)
  const to=siblings.findIndex(g=>g.id===target)
  if(to<0)return groups
  siblings.splice(siblings.indexOf(source),1)
  siblings.splice(to,0,source)
  let index=0
  return groups.map(g=>sameParent(g)?siblings[index++]:g)
}
