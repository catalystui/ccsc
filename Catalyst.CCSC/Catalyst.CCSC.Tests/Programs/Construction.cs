class Item { public int X; }
abstract class Box { public abstract Item Child { get; set; } }
class A : Box { public override Item Child { get; set; } }
class B : Box { public override Item Child { get; set; } }
class Parent { public Item Child; public Parent(Item child) { Child = child; } }
class Derived : Parent { public Derived(int n) : base(new Item { X = n }) { } }

public static class Construction {

    public static int Read(int x, int y) {
        Box box = x > y ? new A() : new B();
        Item old = new Item { X = x };
        box.Child = old;
        Item alias = box.Child;
        box.Child = new Item { X = y };
        Item next = box.Child;
        return alias != null && next != null && alias == old ? alias.X + next.X : -1;
    }

    public static int Nested(int x, int y) {
        Derived d = new Derived(x);
        Item child = d.Child;
        return child != null ? child.X + y : 0;
    }

}
