// Ask UIKit for the second edge swipe while a player is dragging a card.
#import <UIKit/UIKit.h>
#import <objc/runtime.h>

static UIRectEdge gameEdges(id, SEL) { return UIRectEdgeBottom; }
static BOOL autoHideHome(id, SEL) { return YES; }

@interface StS2PhoneLayout : NSObject
@end
@implementation StS2PhoneLayout
+ (void)load {
    Class vc = NSClassFromString(@"GDTViewController");
    if (!vc) return;
    class_replaceMethod(vc, @selector(preferredScreenEdgesDeferringSystemGestures),
                        (IMP)gameEdges, "Q@:");
    class_replaceMethod(vc, @selector(prefersHomeIndicatorAutoHidden),
                        (IMP)autoHideHome, "B@:");
}
@end
