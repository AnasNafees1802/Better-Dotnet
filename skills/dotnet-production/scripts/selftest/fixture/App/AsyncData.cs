namespace Fx;
class AsyncData(AppDb db)
{
    async Task<int> Bad() { var list = db.Products.ToList(); await Task.Yield(); return list.Count; }
}
class SyncData(AppDb db)
{
    int Fine() { var list = db.Products.ToList(); return list.Count; }
}